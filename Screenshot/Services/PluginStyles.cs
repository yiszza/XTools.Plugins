using AwAUI.UI;

namespace Screenshot.Services;

internal static class PluginStyles
{
    private static readonly object Gate = new();
    private static bool _registered;

    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (_registered) return;
            var assembly = typeof(PluginStyles).Assembly;
            var names = assembly.GetManifestResourceNames()
                .Where(n => n.StartsWith("Screenshot.Styles.", StringComparison.Ordinal) && n.EndsWith(".css", StringComparison.Ordinal))
                .OrderBy(n => n, StringComparer.Ordinal);
            foreach (var name in names)
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var reader = new StreamReader(stream);
                AppStyleSheets.RegisterOrUpdate(reader.ReadToEnd(), "Screenshot.Styles.v2." + name);
            }
            _registered = true;
        }
    }
}
