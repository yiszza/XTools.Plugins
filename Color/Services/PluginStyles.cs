using XTools.Plugins.Shared;

namespace Color.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("Color.css");
}
