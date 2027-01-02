using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ScreenshotProbeShared;
using XTools.Contracts;
using XTools.Core;
using XTools.Core.Plugins;
using XTools.Core.Search;
using XTools.Core.Usage;

// Keep the original standalone Screenshot invocation, and accept any staged plugin folder.
var package = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine("Screenshot", "bin", "Release", "net11.0"));
var root = Directory.CreateTempSubdirectory("XTools-HotPlugProbe-");
try
{
    UiPump.RunAsync(() => RunAsync(package, root.FullName));
    Console.WriteLine("Hot-plug smoke ALL PASSED");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Hot-plug FAILED: " + ex);
    return 1;
}
finally
{
    root.Delete(recursive: true);
}

static async Task RunAsync(string package, string root)
{
    using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(package, "plugin.json")));
    var manifest = doc.RootElement;
    var id = manifest.GetProperty("id").GetString()!;
    var assembly = manifest.GetProperty("entryAssembly").GetString()!;
    var icons = manifest.GetProperty("commands").EnumerateArray().Select(c => c.GetProperty("icon").GetString()!);
    foreach (var file in icons.Concat([manifest.GetProperty("icon").GetString()!, assembly,
        Path.ChangeExtension(assembly, "deps.json"), Path.ChangeExtension(assembly, "Localization.dll"),
        "README.md", "README.zh.md"]))
    {
        TestAssert.That(File.Exists(Path.Combine(package, file)), $"Missing package file: {file}");
    }
    var expected = manifest.GetProperty("commands").EnumerateArray()
        .Select(c => c.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();
    TestAssert.That(manifest.GetProperty("contractVersion").GetString() == ContractVersion.Current, "Unexpected contract version");
    TestAssert.That(expected.Length > 0, "No commands declared");
    Console.WriteLine($"Testing {id} on XTools {AppInfo.VersionString}");

    var paths = new AppPaths(root);
    paths.EnsureCreated();
    await using var manager = new PluginManager(paths, NullLogger<PluginManager>.Instance,
        new UsageTracker(paths.UsageFile), UiPump.Dispatcher);
    await manager.InitializeAsync();
    manager.CloseLayoutsAsync = _ => Task.CompletedTask;

    void CheckCommands()
    {
        var info = manager.GetPluginInfo(id);
        TestAssert.That(info is { State: PluginState.Loaded, Enabled: true }, $"{id} not loaded: {info?.Error}");
        var commands = manager.Commands.Where(c => c.PluginId == id).ToArray();
        TestAssert.That(commands.Select(c => c.CommandId).Order(StringComparer.Ordinal).SequenceEqual(expected),
            "Registered commands differ from manifest");
        foreach (var command in commands)
        {
            TestAssert.That(command.ReturnType switch
            {
                CommandReturnType.Ui => command.Handler is IUiCommandHandler,
                CommandReturnType.Results => command.Handler is IResultsCommandHandler,
                CommandReturnType.Action => command.Handler is IActionCommandHandler,
                _ => false,
            }, $"Missing or incompatible handler for {command.Key}");
        }
    }

    WeakReference? previousContext = null;
    WeakReference? previousPlugin = null;

    async Task AssertUnloadedAsync(string label)
    {
        var context = manager.LastUnloadedContext ?? throw new InvalidOperationException($"{label}: no unloaded context");
        var plugin = manager.LastUnloadedPluginReference ?? throw new InvalidOperationException($"{label}: no unloaded plugin");
        TestAssert.That(context != previousContext && plugin != previousPlugin, $"{label}: stale unload references");
        previousContext = context;
        previousPlugin = plugin;
        await AssertCollectedAsync(context, plugin, label);
    }

    var install = await manager.InstallLocalAsync(package);
    TestAssert.That(install.Success, "InstallLocalAsync failed: " + install.Message);
    CheckCommands();
    Console.WriteLine($"PASS InstallLocalAsync and command registration ({expected.Length} commands)");
    await ExerciseAsync(manager, id, dark: true);
    await manager.DisableAsync(id);
    TestAssert.That(!manager.Commands.Any(c => c.PluginId == id), "Commands still present after disable");
    await AssertUnloadedAsync("disable");

    await manager.EnableAsync(id);
    CheckCommands();
    await ExerciseAsync(manager, id, dark: false);
    await manager.ReloadAsync(id);
    await AssertUnloadedAsync("reload");
    CheckCommands();
    Console.WriteLine("PASS Disable, enable, reload and GC");

    var reinstall = await manager.InstallLocalAsync(package);
    TestAssert.That(reinstall.Success, "Same-version reinstall failed: " + reinstall.Message);
    CheckCommands();
    await AssertUnloadedAsync("reinstall");
    Console.WriteLine("PASS Same-version reinstall");

    var installDir = manager.GetPluginInfo(id)!.InstallDirectory;
    await manager.UninstallAsync(id);
    await AssertUnloadedAsync("uninstall");
    TestAssert.That(manager.GetPluginInfo(id) is null && !manager.Commands.Any(c => c.PluginId == id),
        "Plugin still registered after uninstall");
    TestAssert.That(!Directory.Exists(installDir), "Plugin directory still locked: " + installDir);
    Console.WriteLine("PASS Uninstall and file release");
}

// Keep references to handlers, layouts and DOM elements out of the caller's GC assertions.
static async Task ExerciseAsync(PluginManager manager, string id, bool dark)
{
    void SavePreview(AwaProbeHost host, string name)
    {
        var directory = Environment.GetEnvironmentVariable("XTOOLS_PREVIEW_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
            host.SaveScreenshot(Path.Combine(directory, $"{id}-{name}-{(dark ? "dark" : "light")}.png"));
    }

    if (manager.GetPluginInfo(id)!.HasSettings || id == "screenshot")
    {
        await using var settings = manager.GetSettingsPage(id) ?? throw new InvalidOperationException("Settings page null");
        using var host = new AwaProbeHost(1040, 860, dark);
        CheckFirstFrame(settings, "settings");
        host.MountLayout(settings);
        SavePreview(host, "settings");
        if (id == "screenshot") TestAssert.That(host.OneOrNull("sp-root") != null, "Settings DOM missing");
    }

    foreach (var entry in manager.Commands.Where(c => c.PluginId == id && c.ReturnType == CommandReturnType.Ui))
    {
        using var host = new AwaProbeHost(980, 560, dark);
        var context = new ProbeLayoutContext(entry.PluginContext!, entry.CommandId) { ThemeRoot = host.Host.Root.RootElement };
        await using var layout = manager.CreateLayout(entry, context, LauncherInput.FromText(id == "bookmarks" ? "bmgr" : ""))
            ?? throw new InvalidOperationException($"Null layout: {entry.Key}");
        CheckFirstFrame(layout, entry.Key);
        host.MountLayout(layout);
        TestAssert.That(host.One("probe-layout-slot").Children.Any(), $"Empty DOM for {entry.Key}");
        if (id == "iconpacks-gallery" && entry.CommandId == "gallery")
        {
            var pager = host.One("ipg-pager").GetBoundingClientRect();
            TestAssert.That(pager.Height > 0 && pager.Y + pager.Height <= 560, "Gallery pager clipped at 560px");
        }
        if (id == "screenshot")
        {
            var selector = entry.CommandId == "recognize" ? "ocr-root" : "tr-root";
            TestAssert.That(host.OneOrNull(selector) != null, $"Missing {selector}");
        }
        layout.OnSearchTextChanged("");
        host.PumpFrames();
        SavePreview(host, entry.CommandId);
        context.Cancel();
        Console.WriteLine($"PASS {entry.Key} ({(dark ? "dark" : "light")})");
    }

    if (id == "timestamp")
    {
        var convert = manager.Commands.Single(c => c.PluginId == id && c.CommandId == "convert");
        var rows = await manager.QueryAsync(convert, LauncherInput.FromText("1700000000123"), UiPump.Dispatcher, default);
        TestAssert.That(rows.Single(r => r.Id == "seconds").Title == "1700000000" &&
            rows.Single(r => r.Id == "millis").Title == "1700000000123", "Timestamp conversion mismatch");
        TestAssert.That(rows.Single(r => r.Id == "utc").Title == "2023-11-14 22:13:20.123" &&
            rows.Single(r => r.Id == "local").Title.EndsWith(".123"), "Time display lost milliseconds");
        var seconds = await manager.QueryAsync(convert, LauncherInput.FromText("1700000000"), UiPump.Dispatcher, default);
        TestAssert.That(seconds.Single(r => r.Id == "utc").Title == "2023-11-14 22:13:20", "Whole seconds format changed");
        var invalid = await manager.QueryAsync(convert, LauncherInput.FromText("invalid"), UiPump.Dispatcher, default);
        TestAssert.That(invalid.Single().Id == "hint", "Invalid timestamps must return a hint");
    }
}

static void CheckFirstFrame(ILayout layout, string name)
{
    var initial = layout.Root;
    TestAssert.That(initial != null && ReferenceEquals(initial, layout.BuildNode()),
        $"Redundant first render for {name}");
}

static async Task AssertCollectedAsync(WeakReference alc, WeakReference plugin, string label)
{
    for (var i = 0; i < 30 && (alc.IsAlive || plugin.IsAlive); i++)
    {
        await Task.Delay(50);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
    TestAssert.That(!alc.IsAlive && !plugin.IsAlive, $"Still alive after {label}: ALC={alc.IsAlive}, plugin={plugin.IsAlive}");
}
