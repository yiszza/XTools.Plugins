using XTools.Plugins.Shared;

namespace Index.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("Index.css");
}
