using XTools.Plugins.Shared;

namespace IconPacks.Gallery.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("IconGallery.css", "ConvertShapeToPath.css");
}
