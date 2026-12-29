using XTools.Plugins.Shared;

namespace Json.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("Json.css");
}
