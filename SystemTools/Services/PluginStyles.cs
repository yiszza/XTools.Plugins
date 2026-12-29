using XTools.Plugins.Shared;

namespace SystemTools.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("Confirmation.css");
}
