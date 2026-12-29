using XTools.Plugins.Shared;

namespace PowerDisplay.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("PowerDisplay.css");
}
