using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.Styling;
using XTools.Contracts;

namespace IconPacksGalleryProbe;

internal sealed class TestRunner
{
    private int _passed;
    private int _failed;

    public int Failed => _failed;

    public void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        else
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}{(detail is null ? string.Empty : " - " + detail)}");
        }
    }

    public void Summary()
    {
        Console.WriteLine($"测试完成：通过 {_passed}，失败 {_failed}");
    }
}

internal sealed class ProbeLogger : IPluginLogger
{
    public List<string> Errors { get; } = new();
    public void Debug(string message) { }
    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message, Exception? exception = null) => Errors.Add(message);
}

internal sealed class ProbeStorage : IPluginStorage
{
    private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
    public string? Get(string key) => _map.TryGetValue(key, out var value) ? value : null;
    public void Set(string key, string? value)
    {
        if (value is null) _map.Remove(key);
        else _map[key] = value;
    }
    public bool Remove(string key) => _map.Remove(key);
    public IReadOnlyDictionary<string, string> GetAll() => new Dictionary<string, string>(_map);
}

internal sealed class ProbePluginContext : IPluginContext
{
    public ProbePluginContext(string pluginDirectory, string dataDirectory)
    {
        PluginDirectory = pluginDirectory;
        DataDirectory = dataDirectory;
    }

    public string PluginId => "iconpacks-gallery";
    public string PluginDirectory { get; }
    public string DataDirectory { get; }
    public IPluginStorage Storage { get; } = new ProbeStorage();
    public IPluginLogger Log { get; } = new ProbeLogger();
    public Version HostVersion => new(1, 1, 0);
    public IUiDispatcher Dispatcher { get; } = new SyncDispatcher();
}

internal sealed class SyncDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
    public Task InvokeAsync(Action action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            try { action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }
}

internal sealed class ProbeLayoutContext : ILayoutContext
{
    public ProbeLayoutContext(ProbePluginContext plugin, string commandId)
    {
        Plugin = plugin;
        CommandId = commandId;
    }

    public IPluginContext Plugin { get; }
    public string CommandId { get; }
    public CancellationToken CancellationToken { get; } = CancellationToken.None;
    public IUiDispatcher Dispatcher { get; } = new SyncDispatcher();
    public CommandAction? ClosedWith { get; private set; }
    public LauncherInput? SearchInput { get; private set; }

    public void Close(CommandAction action) => ClosedWith = action;
    public void SetSearchInput(LauncherInput? input) => SearchInput = input;
}

internal sealed class ProbeApp : Application
{
    public override void Initialize()
    {
        var fluent = new FluentAvaloniaTheme
        {
            PreferSystemTheme = false,
            PreferUserAccentColor = false,
            CustomAccentColor = Color.Parse("#0067C0"),
        };
        Styles.Add(fluent);

        Resources["SymbolThemeFontFamily"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        Resources.ThemeDictionaries[ThemeVariant.Light] = Tokens(
            "#F3F3F3", "#FBFBFB", "#E5E5E5", "#EBEBEB", "#5F5F5F", "#8A8A8A", "#0D000000", "#F3F3F3", "#E8E8E8",
            "#1A1A1A", "#0067C0", "#D6E8F7", "#005A9C");
        Resources.ThemeDictionaries[ThemeVariant.Dark] = Tokens(
            "#202020", "#2B2B2B", "#373737", "#3A3A3A", "#BDBDBD", "#9A9A9A", "#14FFFFFF", "#333333", "#3D3D3D",
            "#FFFFFF", "#4CC2FF", "#1B3444", "#7FD5FF");
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    private static ResourceDictionary Tokens(
        string page, string card, string cardBorder, string divider, string secondary, string tertiary, string subtle,
        string well, string wellBorder, string primary, string accent, string accentSoft, string accentText) => new()
    {
        ["XFPageBrush"] = new SolidColorBrush(Color.Parse(page)),
        ["XFCardBrush"] = new SolidColorBrush(Color.Parse(card)),
        ["XFCardBorderBrush"] = new SolidColorBrush(Color.Parse(cardBorder)),
        ["XFCardDividerBrush"] = new SolidColorBrush(Color.Parse(divider)),
        ["XFTextSecondaryBrush"] = new SolidColorBrush(Color.Parse(secondary)),
        ["XFTextTertiaryBrush"] = new SolidColorBrush(Color.Parse(tertiary)),
        ["XFSubtleFillBrush"] = new SolidColorBrush(Color.Parse(subtle)),
        ["XFWellBrush"] = new SolidColorBrush(Color.Parse(well)),
        ["XFWellBorderBrush"] = new SolidColorBrush(Color.Parse(wellBorder)),
        ["XToolsPrimaryTextBrush"] = new SolidColorBrush(Color.Parse(primary)),
        ["XToolsAccentBrush"] = new SolidColorBrush(Color.Parse(accent)),
        ["XToolsAccentSoftBrush"] = new SolidColorBrush(Color.Parse(accentSoft)),
        ["XToolsAccentTextBrush"] = new SolidColorBrush(Color.Parse(accentText)),
    };
}