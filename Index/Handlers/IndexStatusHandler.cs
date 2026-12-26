using XTools.Contracts;

namespace Index.Handlers;

/// <summary>
/// 界面命令：显示索引服务状态，并在没有索引服务时提供一条提权建索引的路径。
/// </summary>
internal sealed class IndexStatusHandler : ICommandHandler, IUiCommandHandler
{
    private readonly IPluginContext _plugin;

    public IndexStatusHandler(IPluginContext plugin) => _plugin = plugin;

    public ILayout? CreateLayout(ILayoutContext context, LauncherInput input) =>
        new Views.IndexStatusLayout(context, _plugin);
}
