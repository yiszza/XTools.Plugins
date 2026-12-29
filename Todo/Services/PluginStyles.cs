using XTools.Plugins.Shared;

namespace Todo.Services;

internal static class PluginStyles
{
    public static void EnsureRegistered() => EmbeddedStyles.Register("Todo.css", "Reminder.css");
}
