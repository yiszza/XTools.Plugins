using System.Collections.Concurrent;
using System.Runtime.Loader;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using XTools.Contracts;

namespace IconPacksGalleryProbe;

internal sealed class TestRunner
{
    private int _passed;
    private int _failed;
    public int Failed => _failed;
    public int Passed => _passed;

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

    public void Summary() => Console.WriteLine($"测试完成：通过 {_passed}，失败 {_failed}");
}

internal sealed class ProbeLogger : IPluginLogger
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public void Debug(string message) { }
    public void Info(string message) { }
    public void Warn(string message) => Warnings.Add(message);
    public void Error(string message, Exception? exception = null) => Errors.Add(message);
}

internal sealed class ProbeStorage : IPluginStorage
{
    private readonly Dictionary<string, string> _map;
    public ProbeStorage() : this(new Dictionary<string, string>(StringComparer.Ordinal)) { }
    public ProbeStorage(Dictionary<string, string> shared) => _map = shared;
    public string? Get(string key) => _map.TryGetValue(key, out var value) ? value : null;
    public void Set(string key, string? value)
    {
        if (value is null) _map.Remove(key); else _map[key] = value;
    }
    public bool Remove(string key) => _map.Remove(key);
    public IReadOnlyDictionary<string, string> GetAll() => new Dictionary<string, string>(_map);
}

/// <summary>由测试主线程泵送的 IUiDispatcher，保证所有 UI 变更都在宿主线程执行。</summary>
internal sealed class PumpDispatcher : IUiDispatcher
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly ConcurrentQueue<Action> _queue = new();

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public void Post(Action action) => _queue.Enqueue(action);

    public Task InvokeAsync(Action action)
    {
        if (CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(() =>
        {
            try { action(); tcs.TrySetResult(); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public void Drain()
    {
        while (_queue.TryDequeue(out var action)) action();
    }
}

internal sealed class ProbePluginContext : IPluginContext
{
    public ProbePluginContext(string pluginDirectory, string dataDirectory, IPluginStorage? storage = null, IUiDispatcher? dispatcher = null)
    {
        PluginDirectory = pluginDirectory;
        DataDirectory = dataDirectory;
        Storage = storage ?? new ProbeStorage();
        Dispatcher = dispatcher ?? new PumpDispatcher();
    }

    public string PluginId => "iconpacks-gallery";
    public string PluginDirectory { get; }
    public string DataDirectory { get; }
    public IPluginStorage Storage { get; }
    public IPluginLogger Log { get; } = new ProbeLogger();
    public Version HostVersion => new(0, 2, 0);
    public IUiDispatcher Dispatcher { get; }
}

internal sealed class ProbeLayoutContext : ILayoutContext
{

    public ProbeLayoutContext(ProbePluginContext plugin, string commandId, CancellationToken cancellationToken = default)
    {
        Plugin = plugin;
        CommandId = commandId;
        CancellationToken = cancellationToken;
        Dispatcher = plugin.Dispatcher;
    }


    public IPluginContext Plugin { get; }
    public string CommandId { get; }
    public CancellationToken CancellationToken { get; }
    public IUiDispatcher Dispatcher { get; }
    public Element? ThemeRoot { get; init; }
    public string ResolveThemeColor(string token, string fallback) => ThemeRoot?.GetStyleOverride(token) ?? fallback;
    public CommandAction? ClosedWith { get; private set; }

    public void Close(CommandAction action) => ClosedWith = action;
}

/// <summary>与真实窗口 CSS 变量一致的 AwAUI Headless 宿主，用于组件交互测试与截图。</summary>
internal sealed class HeadlessGalleryHost : IDisposable
{
    private readonly HeadlessPlatform _platform;
    private readonly HeadlessWindow _window;
    public UIHost Host { get; }
    public PumpDispatcher Pump { get; }

    private static readonly Lazy<FontCollection> SharedFonts = new(() =>
    {
        var fc = new FontCollection();
        var winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        try { fc.SystemFonts = new DirectorySystemFontProvider(new[] { winFonts }); } catch { }
        foreach (var f in new[] { "msyh.ttc", "msyhbd.ttc", "segoeui.ttf", "segoeuib.ttf", "consola.ttf", "segoemsl.ttf", "Segoe Fluent Icons.ttf", "segmdl2.ttf" })
        {
            var full = Path.Combine(winFonts, f);
            if (File.Exists(full)) { try { fc.RegisterFile(full); } catch { } }
        }
        return fc;
    });

    public HeadlessGalleryHost(int width, int height, bool dark, PumpDispatcher pump, string accentHex = "#0067C0")
    {
        Pump = pump;
        _platform = new HeadlessPlatform();
        var options = new WindowOptions { Size = new AwAUI.Size(width, height) };
        _window = (HeadlessWindow)_platform.CreateWindow(options);
        var fonts = SharedFonts.Value;
        Host = new UIHost(_window, new SoftwareRenderBackend(), new DefaultTextEngine(fonts), _platform.Dispatcher, _platform.HeadlessSettings, options);
        Host.UseFluentTheme();
        FluentTheme.SetVariant(Host.Root, dark ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
        _window.Show();

        var rootEl = Host.Root.RootElement;
        rootEl.SetAttributeOverride("data-aw-fluent", "");
        rootEl.SetStyleOverrides(new Dictionary<string, string>
        {
            ["--xt-bg"] = dark ? "#202020" : "#f3f3f3",
            ["--xt-card"] = dark ? "#2b2b2b" : "#fbfbfb",
            ["--xt-surface"] = dark ? "#202020" : "#f3f3f3",
            ["--xt-well"] = dark ? "#303030" : "#f5f5f5",
            ["--xt-control"] = dark ? "#383838" : "#ffffff",
            ["--xt-error"] = dark ? "#ff99a4" : "#c42b1c",
            ["--xt-ink"] = dark ? "#f7f7f7" : "#191919",
            ["--xt-secondary"] = dark ? "#c8c8c8" : "#606060",
            ["--xt-line"] = dark ? "#3b3b3b" : "#e2e2e2",
            ["--xt-divider"] = dark ? "#3b3b3b" : "#eaeaea",
            ["--xt-hover"] = dark ? "#ffffff09" : "#00000006",
            ["--xt-selection"] = dark ? "#ffffff12" : "#0000000a",
            ["--xt-tertiary"] = dark ? "#9a9a9a" : "#8a8a8a",
            ["--xt-accent-ink"] = dark ? "#7fd5ff" : "#005a9c",
            ["--xt-subtle-fill"] = dark ? "#ffffff14" : "#0000000d",
            ["--xt-seg-hover"] = dark ? "#28516d" : "#bfe2fa",
            ["--xt-accent"] = accentHex,
            ["--xt-accent-hover"] = accentHex,
            ["--xt-accent-pressed"] = accentHex,
            ["--xt-accent-text"] = "#ffffff",
            ["--xt-accent-soft"] = dark ? "#1B3444" : "#D6E8F7",
            ["--xt-accent-border"] = accentHex,
            ["--aw-bg"] = dark ? "#202020" : "#f3f3f3",
            ["--aw-surface"] = dark ? "#2b2b2b" : "#fbfbfb",
            ["--aw-text"] = dark ? "#f7f7f7" : "#191919",
            ["--aw-text-muted"] = dark ? "#c8c8c8" : "#606060",
            ["--aw-border"] = dark ? "#3b3b3b" : "#e2e2e2",
            ["--aw-control"] = dark ? "#383838" : "#ffffff",
            ["--aw-control-hover"] = dark ? "#303030" : "#f5f5f5",
            ["--aw-control-pressed"] = dark ? "#303030" : "#f5f5f5",
            ["--aw-control-edge"] = dark ? "#3b3b3b" : "#e2e2e2",
            ["--aw-accent"] = accentHex,
            ["--aw-accent-text"] = "#ffffff",
            ["--aw-font-family"] = "'Microsoft YaHei UI', 'Segoe UI', sans-serif",
            ["--aw-font-size"] = "14px",
            ["--aw-line-height"] = "20px",
            ["--aw-radius"] = "6px",
            ["--aw-control-height"] = "32px",
        }.ToArray());
    }

    public void MountLayout(ILayout layout)
    {
        Host.Mount(new TestLayoutHost(layout));
        PumpFrames();
    }

    public void Mount(Node node)
    {
        Host.Mount(node);
        PumpFrames();
    }

    public void PumpFrames()
    {
        for (var i = 0; i < 3; i++)
        {
            Pump.Drain();
            Host.RunFrame();
        }
        Pump.Drain();
    }

    public void PumpUntil(Task task, int timeoutMs = 10000)
    {
        var start = Environment.TickCount64;
        while (!task.IsCompleted)
        {
            if (Environment.TickCount64 - start > timeoutMs)
                throw new TimeoutException("Timed out pumping task.");
            Pump.Drain();
            Host.RunFrame();
            Thread.Sleep(8);
        }
        task.GetAwaiter().GetResult();
        PumpFrames();
    }

    public List<Element> MountedByClass(string className)
    {
        var result = new List<Element>();
        void Visit(Element el)
        {
            if (el.HasClass(className)) result.Add(el);
            foreach (var child in el.Children) Visit(child);
        }
        Visit(Host.Root.RootElement);
        return result;
    }

    public Element? MountedByTag(string tag)
    {
        Element? Find(Element el)
        {
            if (el.Tag == tag) return el;
            foreach (var child in el.Children) if (Find(child) is { } found) return found;
            return null;
        }
        return Find(Host.Root.RootElement);
    }

    public void SaveScreenshot(string path)
    {
        PumpFrames();
        using var shot = Host.CaptureSnapshot(1) ?? throw new InvalidOperationException("CaptureSnapshot returned null");
        PngCodec.Save(shot, path);
    }

    public void Unmount()
    {
        try { Host.Unmount(); } catch { }
        PumpFrames();
    }

    public void Dispose()
    {
        Unmount();
        try { Host.Dispose(); } catch { }
    }
}

internal sealed class TestLayoutHost : Component
{
    private readonly ILayout _layout;
    public TestLayoutHost(ILayout layout) => _layout = layout;
    protected override void OnMount() => _layout.LayoutInvalidated += OnInvalidated;
    protected override void OnUnmount() => _layout.LayoutInvalidated -= OnInvalidated;
    private void OnInvalidated() { if (IsMounted) Invalidate(); }
    protected override Node Build()
    {
        try { return new Div { Class = "test-layout-slot", Children = [_layout.BuildNode()] }; }
        catch { return new Div(); }
    }
}
