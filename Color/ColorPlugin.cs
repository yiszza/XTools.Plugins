using XTools.Contracts;
using Color.Services;
using Color.Views;
using Color.Localization;

namespace Color;

/// <summary>
/// 取色器插件入口：屏幕取色（action）与颜色转换面板（ui）。
/// Entry point of the color picker plugin: pick color from screen (action) and color converter panel (ui).
/// </summary>
public sealed class ColorPlugin : IPlugin
{
    private IPluginContext? _context;
    private ColorStore? _store;
    private PickerSession? _picker;

    /// <inheritdoc />
    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var store = new ColorStore(context.Storage, context.Log);
        var presenter = new PickerOverlayPresenter(context.Dispatcher, context.Log);
        _store = store;
        _picker = new PickerSession(context, store, presenter);
        _context = context;
        context.Log.Info("取色器已初始化。");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        var context = _context ?? throw new InvalidOperationException(Strings.color_color_plugin_013.CurrentValue);
        var store = _store ?? throw new InvalidOperationException(Strings.color_color_plugin_012.CurrentValue);
        var picker = _picker ?? throw new InvalidOperationException(Strings.color_color_plugin_011.CurrentValue);
        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["pick"] = new PickHandler(picker),
            ["palette"] = new PaletteHandler(context, store),
        };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var picker = _picker;
        _picker = null;
        _store = null;
        _context = null;
        if (picker is not null)
        {
            await picker.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>“屏幕取色”动作命令处理器。</summary>
internal sealed class PickHandler : ICommandHandler, IActionCommandHandler
{
    private readonly PickerSession _session;

    public PickHandler(PickerSession session)
    {
        _session = session;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input) =>
        _session.StartAsync(context);
}

/// <summary>“颜色转换”界面命令处理器：解析输入并创建全新的面板布局。</summary>
internal sealed class PaletteHandler : IUiCommandHandler, IInputMatcher
{
    public bool CanMatch(LauncherInput input)
    {
        var text = input.Text;
        if (ColorLayout.TryStripCommandPrefix(text, out _))
        {
            return true;
        }

        return text.Length is > 0 and <= 256
            && (text[0] == '#' || text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("hsl", StringComparison.OrdinalIgnoreCase))
            && ColorCodec.TryParse(text, out _, out _);
    }

    private readonly IPluginContext _plugin;
    private readonly ColorStore _store;

    public PaletteHandler(IPluginContext plugin, ColorStore store)
    {
        _plugin = plugin;
        _store = store;
    }

    public ILayout? CreateLayout(ILayoutContext context, LauncherInput input)
    {
        ArgumentNullException.ThrowIfNull(context);
        var initial = ColorLayout.ParseInitialInput(input?.Text, _store.LoadRecent());
        return new ColorLayout(context, _plugin, _store, initial);
    }
}
