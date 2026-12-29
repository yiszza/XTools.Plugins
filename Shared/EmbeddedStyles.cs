using AwAUI.UI;

namespace XTools.Plugins.Shared;

/// <summary>
/// Linked into each plugin. Only CSS text and a stable key cross the load-context boundary.
/// A reloaded plugin replaces its previous styles, even when the assembly version is unchanged.
/// </summary>
internal static class EmbeddedStyles
{
    private static readonly Lock Gate = new();
    private static bool _registered;

    public static void Register(params ReadOnlySpan<string> files)
    {
        lock (Gate)
        {
            if (_registered) return;
            var assembly = typeof(EmbeddedStyles).Assembly;
            var prefix = assembly.GetName().Name + ".Styles.";
            var sheets = new string[files.Length];
            for (int i = 0; i < files.Length; i++)
            {
                var name = prefix + files[i];
                using var stream = assembly.GetManifestResourceStream(name)
                    ?? throw new InvalidOperationException($"Missing embedded stylesheet {name}");
                using var reader = new StreamReader(stream);
                sheets[i] = reader.ReadToEnd();
            }

            AppStyleSheets.RegisterOrUpdate(string.Join("\n", sheets), prefix + "v2");
            _registered = true;
        }
    }
}
