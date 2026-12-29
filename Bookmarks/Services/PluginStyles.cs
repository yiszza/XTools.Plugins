using XTools.Plugins.Shared;

namespace Bookmarks.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("Bookmarks.css");
}
