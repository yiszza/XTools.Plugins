using XTools.Plugins.Shared;

namespace Encode.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("Encode.css");
}
