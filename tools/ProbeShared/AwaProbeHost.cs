using System.Collections.Concurrent;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using XTools.Contracts;

namespace ScreenshotProbeShared;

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

internal sealed class ProbeSyncContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
    public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));
    public override void Send(SendOrPostCallback d, object? state) => d(state);
    public void Drain() { while (_queue.TryDequeue(out var item)) item.Callback(item.State); }
}

internal static class UiPump
{
    public static readonly HeadlessPlatform Platform = new();
    public static readonly PumpDispatcher Dispatcher = new();
    private static ProbeSyncContext? _context;

    public static void RunAsync(Func<Task> body)
    {
        var previous = SynchronizationContext.Current;
        var context = new ProbeSyncContext();
        _context = context;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = body();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Tick();
                if (sw.ElapsedMilliseconds > 120000) throw new TimeoutException("UI pump timed out: " + task.Exception);
                Thread.Sleep(5);
            }
            for (var i = 0; i < 8; i++) { Tick(); Thread.Sleep(2); }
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
        Dispatcher.Drain();
        // Focused inputs can post delayed caret callbacks after their window closes.
        // Drain the platform queue throughout teardown, including while polling for GC.
        Platform.RunFrame();
        _context?.Drain();
    }

    public static void PumpFor(int milliseconds, Action? onTick = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < milliseconds)
        {
            Tick();
            onTick?.Invoke();
            Thread.Sleep(5);
        }
        Tick();
    }
}

internal sealed class AwaProbeHost : IDisposable
{
    private readonly HeadlessPlatform _platform;
    private readonly HeadlessWindow _window;
    public UIHost Host { get; }

    private static readonly Lazy<FontCollection> SharedFonts = new(() =>
    {
        var fc = new FontCollection();
        var winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        try { fc.SystemFonts = new DirectorySystemFontProvider([winFonts]); } catch { }
        foreach (var file in new[] { "msyh.ttc", "msyhbd.ttc", "segoeui.ttf", "segoeuib.ttf", "consola.ttf", "Segoe Fluent Icons.ttf", "segmdl2.ttf" })
        {
            var full = Path.Combine(winFonts, file);
            if (File.Exists(full)) { try { fc.RegisterFile(full); } catch { } }
        }
        return fc;
    });

    public AwaProbeHost(int width, int height, bool dark = true)
    {
        _platform = UiPump.Platform;
        var options = new WindowOptions { Size = new AwAUI.Size(width, height) };
        _window = (HeadlessWindow)_platform.CreateWindow(options);
        Host = new UIHost(_window, new SoftwareRenderBackend(), new DefaultTextEngine(SharedFonts.Value), _platform.Dispatcher, _platform.HeadlessSettings, options);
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
            ["--xt-success"] = dark ? "#6ccb5f" : "#0f7b0f",
            ["--xt-warning"] = dark ? "#fce100" : "#9d5d00",
            ["--xt-warning-soft"] = dark ? "#433822" : "#fff4ce",
            ["--xt-error"] = dark ? "#ff99a4" : "#c42b1c",
            ["--xt-error-soft"] = dark ? "#472b30" : "#fde7e9",
            ["--xt-ink"] = dark ? "#ffffff" : "#1a1a1a",
            ["--xt-secondary"] = dark ? "#bdbdbd" : "#5f5f5f",
            ["--xt-tertiary"] = dark ? "#9a9a9a" : "#8a8a8a",
            ["--xt-line"] = dark ? "#373737" : "#e5e5e5",
            ["--xt-divider"] = dark ? "#3a3a3a" : "#ebebeb",
            ["--xt-subtle-fill"] = dark ? "#ffffff14" : "#0000000d",
            ["--xt-accent"] = "#0067C0",
            ["--xt-accent-hover"] = "#0059a8",
            ["--xt-seg-hover"] = dark ? "#28516d" : "#bfe2fa",
            ["--xt-accent-text"] = "#ffffff",
            ["--xt-accent-soft"] = dark ? "#1b3444" : "#d6e8f7",
            ["--xt-accent-ink"] = dark ? "#7fd5ff" : "#005a9c",
            ["--aw-bg"] = dark ? "#202020" : "#f3f3f3",
            ["--aw-surface"] = dark ? "#2b2b2b" : "#fbfbfb",
            ["--aw-text"] = dark ? "#ffffff" : "#1a1a1a",
            ["--aw-text-muted"] = dark ? "#bdbdbd" : "#5f5f5f",
            ["--aw-border"] = dark ? "#373737" : "#e5e5e5",
            ["--aw-control"] = dark ? "#383838" : "#ffffff",
            ["--aw-accent"] = "#0067C0",
            ["--aw-accent-text"] = "#ffffff",
            ["--aw-danger"] = "#c42b1c",
            ["--aw-success"] = "#107c10",
            ["--aw-warning"] = "#9d5d00",
            ["--aw-font-family"] = "'Segoe UI Variable Text', 'Segoe UI', 'Microsoft YaHei UI', sans-serif",
            ["--aw-font-size"] = "14px",
            ["--aw-line-height"] = "20px",
            ["--aw-radius"] = "6px",
            ["--aw-control-height"] = "32px",
        }.ToArray());
    }

    public void MountNode(Node node) { Host.Mount(node); PumpFrames(); }
    public void MountLayout(ILayout layout) { MountNode(new LayoutHostNode(layout)); }

    public void PumpFrames()
    {
        for (var i = 0; i < 4; i++) { UiPump.Tick(); Host.RunFrame(); }
        UiPump.Tick();
    }

    public List<Element> ByClass(string className)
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

    public Element? OneOrNull(string className) => ByClass(className).FirstOrDefault();
    public Element One(string className) => ByClass(className).FirstOrDefault() ?? throw new InvalidOperationException("Element not found: ." + className);

    public void ClickClass(string className)
    {
        var el = One(className);
        Host.Root.Input.DispatchClick(el);
        PumpFrames();
    }

    public T DescendantOfType<T>(string? className = null) where T : Element
    {
        foreach (var root in className is null ? new List<Element> { Host.Root.RootElement } : ByClass(className))
        {
            if (root is T t) return t;
            var found = FindT<T>(root);
            if (found is not null) return found;
        }
        throw new InvalidOperationException("Descendant of type " + typeof(T).Name + " not found under " + (className ?? "root"));
    }

    private static T? FindT<T>(Element el) where T : Element
    {
        foreach (var child in el.Children)
        {
            if (child is T t) return t;
            var nested = FindT<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    public void SaveScreenshot(string path)
    {
        PumpFrames();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var shot = Host.CaptureSnapshot(1) ?? throw new InvalidOperationException("CaptureSnapshot returned null");
        PngCodec.Save(shot, path);
    }

    public void Unmount() { Host.Unmount(); PumpFrames(); }
    public void Dispose()
    {
        try { Unmount(); }
        finally
        {
            try { Host.Dispose(); }
            finally { _window.Dispose(); }
        }
    }

    private sealed class LayoutHostNode : Component
    {
        private readonly ILayout _layout;
        public LayoutHostNode(ILayout layout) => _layout = layout;
        protected override void OnMount() => _layout.LayoutInvalidated += OnInvalidated;
        protected override void OnUnmount() => _layout.LayoutInvalidated -= OnInvalidated;
        private void OnInvalidated() { if (IsMounted) Invalidate(); }
        protected override Node Build() => new Div { Class = "probe-layout-slot", Children = [_layout.BuildNode()] };
    }
}

internal sealed class ProbeStorage : IPluginStorage
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    public int WriteCount { get; private set; }
    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;
    public void Set(string key, string? value)
    {
        WriteCount++;
        if (value is null) _values.Remove(key); else _values[key] = value;
    }
    public bool Remove(string key) { WriteCount++; return _values.Remove(key); }
    public IReadOnlyDictionary<string, string> GetAll() => _values;
}

internal sealed class ProbeLogger : IPluginLogger
{
    public void Debug(string message) { }
    public void Info(string message) { }
    public void Warn(string message) => Console.WriteLine("[warn] " + message);
    public void Error(string message, Exception? exception = null) => Console.WriteLine("[error] " + message + (exception is null ? "" : ": " + exception.Message));
}

internal sealed class ProbePluginContext : IPluginContext
{
    public ProbePluginContext(IUiDispatcher dispatcher, string? dataDirectory = null)
    {
        Dispatcher = dispatcher;
        DataDirectory = dataDirectory ?? Path.Combine(Path.GetTempPath(), "XTools-ScreenshotProbe", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
    }
    public string PluginId => "screenshot";
    public string PluginDirectory => AppContext.BaseDirectory;
    public string DataDirectory { get; }
    public Version HostVersion => new(0, 2, 0);
    public IPluginStorage Storage { get; } = new ProbeStorage();
    public IPluginLogger Log { get; } = new ProbeLogger();
    public IUiDispatcher Dispatcher { get; }
}

internal sealed class ProbeLayoutContext : ILayoutContext
{
    private readonly CancellationTokenSource _cts = new();
    public ProbeLayoutContext(IPluginContext plugin, string commandId = "recognize") { Plugin = plugin; CommandId = commandId; }
    public IPluginContext Plugin { get; }
    public string CommandId { get; }
    public CancellationToken CancellationToken => _cts.Token;
    public IUiDispatcher Dispatcher => Plugin.Dispatcher;
    public Element? ThemeRoot { get; init; }
    public string ResolveThemeColor(string token, string fallback) => ThemeRoot?.GetStyleOverride(token) ?? fallback;
    public CommandAction? ClosedWith { get; private set; }
    public void Close(CommandAction action) => ClosedWith = action;
    public void Cancel() { try { _cts.Cancel(); } catch { } }
}

internal static class TestAssert
{
    public static void That(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
    }

    public static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string message)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("WAIT TIMEOUT: " + message);
            UiPump.PumpFor(20);
        }
        UiPump.PumpFor(20);
    }
}
