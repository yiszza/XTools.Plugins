using System.Collections.Concurrent;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using XTools.Contracts;

namespace JsonProbe;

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
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    public void Drain()
    {
        while (_queue.TryDequeue(out var action))
        {
            action();
        }
    }
}

internal sealed class PumpSynchronizationContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

    public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

    public override void Send(SendOrPostCallback d, object? state) => d(state);

    public void RunPending()
    {
        while (_queue.TryDequeue(out var item))
        {
            item.Callback(item.State);
        }
    }
}

internal sealed class ProbeLogger : IPluginLogger
{
    public List<string> Messages { get; } = [];

    public void Debug(string message) => Messages.Add(message);
    public void Info(string message) => Messages.Add(message);
    public void Warn(string message) => Messages.Add(message);
    public void Error(string message, Exception? exception = null) => Messages.Add(message);
}

internal sealed class ProbeStorage : IPluginStorage
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string key) => _values.GetValueOrDefault(key);

    public void Set(string key, string? value)
    {
        if (value is null)
        {
            _values.Remove(key);
        }
        else
        {
            _values[key] = value;
        }
    }

    public bool Remove(string key) => _values.Remove(key);

    public IReadOnlyDictionary<string, string> GetAll() => _values;
}

internal sealed class ProbePluginContext : IPluginContext
{
    public ProbePluginContext(string pluginDirectory, string dataDirectory, IUiDispatcher dispatcher)
    {
        PluginDirectory = pluginDirectory;
        DataDirectory = dataDirectory;
        Dispatcher = dispatcher;
    }

    public string PluginId => "json-editor";
    public string PluginDirectory { get; }
    public string DataDirectory { get; }
    public IPluginStorage Storage { get; } = new ProbeStorage();
    public IPluginLogger Log { get; } = new ProbeLogger();
    public Version HostVersion => new(0, 2, 0);
    public IUiDispatcher Dispatcher { get; }
}

internal sealed class ProbeLayoutContext : ILayoutContext
{
    private readonly CancellationTokenSource _cts = new();

    public ProbeLayoutContext(IPluginContext plugin, IUiDispatcher dispatcher)
    {
        Plugin = plugin;
        Dispatcher = dispatcher;
    }

    public IPluginContext Plugin { get; }
    public string CommandId => "edit";
    public CancellationToken CancellationToken => _cts.Token;
    public IUiDispatcher Dispatcher { get; }
    public CommandAction? ClosedWith { get; private set; }
    public LauncherInput? SearchInput { get; private set; }

    public void Close(CommandAction action) => ClosedWith = action;

    public void SetSearchInput(LauncherInput? input) => SearchInput = input;

    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose() => _cts.Dispose();
}

internal sealed class HeadlessJsonHost : IDisposable
{
    private readonly HeadlessPlatform _platform;
    private readonly HeadlessWindow _window;

    public UIHost Host { get; }
    public HeadlessWindow Window => _window;
    public PumpDispatcher Pump { get; }

    private static readonly Lazy<FontCollection> SharedFonts = new(() =>
    {
        var fc = new FontCollection();
        var winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        try
        {
            fc.SystemFonts = new DirectorySystemFontProvider([winFonts]);
        }
        catch
        {
        }

        foreach (var file in new[]
                 {
                     "msyh.ttc", "msyhbd.ttc", "segoeui.ttf", "segoeuib.ttf",
                     "consola.ttf", "cascadiamono.ttf", "Segoe Fluent Icons.ttf", "segmdl2.ttf",
                 })
        {
            var full = Path.Combine(winFonts, file);
            if (File.Exists(full))
            {
                try { fc.RegisterFile(full); } catch { }
            }
        }

        return fc;
    });

    public HeadlessJsonHost(int width, int height, bool dark, PumpDispatcher pump, string accentHex = "#0067C0")
    {
        Pump = pump;
        _platform = new HeadlessPlatform();
        var options = new WindowOptions { Size = new AwAUI.Size(width, height) };
        _window = (HeadlessWindow)_platform.CreateWindow(options);
        Host = new UIHost(
            _window,
            new SoftwareRenderBackend(),
            new DefaultTextEngine(SharedFonts.Value),
            _platform.Dispatcher,
            _platform.HeadlessSettings,
            options);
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
            ["--xt-well"] = dark ? "#333333" : "#f3f3f3",
            ["--xt-control"] = dark ? "#383838" : "#ffffff",
            ["--xt-error"] = dark ? "#ff99a4" : "#c42b1c",
            ["--xt-success"] = dark ? "#6ccb5f" : "#0f7b0f",
            ["--xt-warning"] = dark ? "#fce100" : "#9d5d00",
            ["--xt-ink"] = dark ? "#ffffff" : "#1a1a1a",
            ["--xt-secondary"] = dark ? "#bdbdbd" : "#5f5f5f",
            ["--xt-tertiary"] = dark ? "#9a9a9a" : "#8a8a8a",
            ["--xt-line"] = dark ? "#373737" : "#e5e5e5",
            ["--xt-divider"] = dark ? "#3a3a3a" : "#ebebeb",
            ["--xt-hover"] = dark ? "#ffffff09" : "#00000006",
            ["--xt-selection"] = dark ? "#ffffff12" : "#0000000a",
            ["--xt-subtle-fill"] = dark ? "#ffffff14" : "#0000000d",
            ["--xt-accent"] = accentHex,
            ["--xt-accent-hover"] = accentHex,
            ["--xt-accent-pressed"] = accentHex,
            ["--xt-accent-text"] = luminance(accentHex) > 160 ? "#082739" : "#ffffff",
            ["--xt-accent-soft"] = dark ? "#1b3444" : "#d6e8f7",
            ["--xt-accent-ink"] = dark ? "#7fd5ff" : "#005a9c",
            ["--xt-accent-border"] = accentHex,
            ["--aw-bg"] = dark ? "#202020" : "#f3f3f3",
            ["--aw-surface"] = dark ? "#2b2b2b" : "#fbfbfb",
            ["--aw-text"] = dark ? "#ffffff" : "#1a1a1a",
            ["--aw-text-muted"] = dark ? "#bdbdbd" : "#5f5f5f",
            ["--aw-border"] = dark ? "#373737" : "#e5e5e5",
            ["--aw-control"] = dark ? "#383838" : "#ffffff",
            ["--aw-control-hover"] = dark ? "#333333" : "#f3f3f3",
            ["--aw-control-pressed"] = dark ? "#333333" : "#f3f3f3",
            ["--aw-control-edge"] = dark ? "#373737" : "#e5e5e5",
            ["--aw-accent"] = accentHex,
            ["--aw-accent-text"] = "#ffffff",
            ["--aw-font-family"] = "'Segoe UI Variable Text', 'Segoe UI', 'Microsoft YaHei UI', sans-serif",
            ["--aw-font-size"] = "14px",
            ["--aw-line-height"] = "20px",
            ["--aw-radius"] = "6px",
            ["--aw-control-height"] = "32px",
        }.ToArray());
    }

    private static double luminance(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#') return 0;
        var r = Convert.ToInt32(hex[1..3], 16);
        var g = Convert.ToInt32(hex[3..5], 16);
        var b = Convert.ToInt32(hex[5..7], 16);
        return r * 0.299 + g * 0.587 + b * 0.114;
    }

    public void MountLayout(ILayout layout)
    {
        Host.Mount(new TestLayoutHost(layout));
        PumpFrames();
    }

    public void PumpFrames()
    {
        for (var i = 0; i < 4; i++)
        {
            Pump.Drain();
            Host.RunFrame();
        }
        Pump.Drain();
    }

    public List<Element> MountedByClass(string className)
    {
        var result = new List<Element>();
        void Visit(Element element)
        {
            if (element.HasClass(className)) result.Add(element);
            foreach (var child in element.Children) Visit(child);
        }
        Visit(Host.Root.RootElement);
        return result;
    }

    public void SaveScreenshot(string path)
    {
        PumpFrames();
        using var shot = Host.CaptureSnapshot(1)
            ?? throw new InvalidOperationException("CaptureSnapshot returned null");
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

    private void OnInvalidated()
    {
        if (IsMounted) Invalidate();
    }

    protected override Node Build()
    {
        try
        {
            return new Div { Class = "test-layout-slot", Children = [_layout.BuildNode()] };
        }
        catch
        {
            return new Div();
        }
    }
}
