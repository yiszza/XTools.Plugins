using System.Collections.Concurrent;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using XTools.Contracts;

namespace ColorProbe;

internal sealed class PumpDispatcher : IUiDispatcher
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly ConcurrentQueue<Action> _queue = new();
    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;
    public void Post(Action action) => _queue.Enqueue(action);
    public Task InvokeAsync(Action action)
    {
        if (CheckAccess()) { action(); return Task.CompletedTask; }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(() => { try { action(); tcs.TrySetResult(); } catch (Exception ex) { tcs.TrySetException(ex); } });
        return tcs.Task;
    }
    public void Drain() { while (_queue.TryDequeue(out var a)) a(); }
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

internal sealed class HeadlessColorHost : IDisposable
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

    public HeadlessColorHost(int width, int height, bool dark, PumpDispatcher pump, string accentHex = "#0067C0")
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
            ["--xt-error-soft"] = dark ? "#472b30" : "#fde7e9",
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

    public void Resize(int width, int height)
    {
        _window.Resize(new AwAUI.Size(width, height), 1.0);
        _window.SetClientSize(new AwAUI.Size(width, height));
        PumpFrames();
    }

    public void SetTheme(bool dark)
    {
        FluentTheme.SetVariant(Host.Root, dark ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
        Host.Root.RootElement.SetStyleOverrides(new Dictionary<string, string>
        {
            ["--xt-bg"] = dark ? "#202020" : "#f3f3f3",
            ["--xt-card"] = dark ? "#2b2b2b" : "#fbfbfb",
            ["--xt-well"] = dark ? "#333333" : "#f3f3f3",
            ["--xt-error"] = dark ? "#ff99a4" : "#c42b1c",
            ["--xt-error-soft"] = dark ? "#472b30" : "#fde7e9",
            ["--xt-ink"] = dark ? "#ffffff" : "#1a1a1a",
            ["--xt-secondary"] = dark ? "#bdbdbd" : "#5f5f5f",
            ["--xt-tertiary"] = dark ? "#9a9a9a" : "#8a8a8a",
            ["--xt-line"] = dark ? "#373737" : "#e5e5e5",
            ["--xt-divider"] = dark ? "#3a3a3a" : "#ebebeb",
            ["--xt-subtle-fill"] = dark ? "#ffffff14" : "#0000000d",
            ["--xt-accent"] = "#0067C0",
            ["--xt-accent-soft"] = dark ? "#1b3444" : "#d6e8f7",
            ["--xt-accent-ink"] = dark ? "#7fd5ff" : "#005a9c",
            ["--aw-bg"] = dark ? "#202020" : "#f3f3f3",
            ["--aw-surface"] = dark ? "#2b2b2b" : "#fbfbfb",
            ["--aw-text"] = dark ? "#ffffff" : "#1a1a1a",
            ["--aw-text-muted"] = dark ? "#bdbdbd" : "#5f5f5f",
            ["--aw-border"] = dark ? "#373737" : "#e5e5e5",
            ["--aw-control"] = dark ? "#383838" : "#ffffff",
        }.ToArray());
        PumpFrames();
    }

    public void MountNode(AwAUI.UI.Node node) { Host.Mount(node); PumpFrames(); }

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
            return new Div { Class = "test-layout-slot", Style = "width: 100%; max-width: 100%; box-sizing: border-box;", Children = [_layout.BuildNode()] };
        }
        catch
        {
            return new Div();
        }
    }
}

internal static class UiPump
{
    public static readonly PumpDispatcher Dispatcher = new();
    private static UiSyncContext? _context;
    public static Action? FrameTick { get; set; }

    public static void RunAsync(Func<Task> body)
    {
        var previous = SynchronizationContext.Current;
        var context = new UiSyncContext();
        _context = context;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = body();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Tick();
                if (sw.ElapsedMilliseconds > 180000) throw new TimeoutException("Color UI pump timed out.");
                Thread.Sleep(5);
            }
            for (var i = 0; i < 5; i++) { Tick(); Thread.Sleep(2); }
            task.GetAwaiter().GetResult();
        }
        finally
        {
            _context = null;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void Tick()
    {
        _context?.Drain();
        while (ColorUiQueue.Items.TryDequeue(out var queued)) queued();
        Dispatcher.Drain();
        FrameTick?.Invoke();
        _context?.Drain();
    }
}

internal sealed class UiSyncContext : SynchronizationContext
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback, object?)> _q = new();
    public override void Post(SendOrPostCallback d, object? state) => _q.Enqueue((d, state));
    public override void Send(SendOrPostCallback d, object? state) => d(state);
    public void Drain() { while (_q.TryDequeue(out var item)) item.Item1(item.Item2); }
}

internal sealed class HeadlessOverlayHandle : Color.Views.IPickerOverlayWindowHandle
{
    private readonly HeadlessColorHost _host;
    private readonly Color.Views.PickerOverlayView _view;
    private bool _open;

    public HeadlessOverlayHandle(Color.Capture.DesktopFrame frame, Color.Views.PickerOverlayInteraction interaction)
    {
        Frame = frame;
        _view = new Color.Views.PickerOverlayView(frame, interaction);
        _host = new HeadlessColorHost((int)Math.Ceiling(frame.Width / frame.Scale), (int)Math.Ceiling(frame.Height / frame.Scale), true, UiPump.Dispatcher);
        _host.MountNode(_view);
    }

    public Color.Capture.DesktopFrame Frame { get; }
    public bool IsOpen => _open;
    public void Show() => _open = true;
    public void Activate() { }
    public void FocusForInput() => _view.FocusRoot();
    public void UpdateMagnifier(bool visible, Color.Capture.DesktopFrame frame, int sampleX, int sampleY) => _view.UpdateMagnifier(visible, frame, sampleX, sampleY);
    public void SetFailureVisible(bool visible) => _view.SetFailureVisible(visible);
    public Task<bool> WriteTextAsync(string text, CancellationToken cancellationToken) => _host.Window.Clipboard.SetTextAsync(text, cancellationToken);
    public void DetachAndDispose()
    {
        _open = false;
        _host.Dispose();
    }
}
