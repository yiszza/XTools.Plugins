using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using OcrProbe;
using XTools.Contracts;
using Screenshot.Capture;
using Screenshot.Ocr;
using Screenshot.Views;

Console.OutputEncoding = Encoding.UTF8;

var samplePath = @"C:\Users\PC\Desktop\XTools.Plugins\_smoke\ocr-sample.png";
var context = new ProbeContext(new ProbeDispatcher());
await using var engine = new OcrEngine(context);

if (args.Length >= 1 && args[0] == "--models")
{
    // 依次用 tiny / small / medium 识别同一张示例图，再切回 tiny 验证重载路径。
    var imagePath = args.Length >= 2 ? args[1] : samplePath;
    var src = OcrSource.FromInput(LauncherInput.FromImage(string.Empty, imagePath));
    if (src is null)
    {
        Console.WriteLine("source = null");
        return 1;
    }

    using var bitmap = ImageDecoder.Load(src);
    var image = ImageDecoder.ToBgra32(bitmap);
    foreach (var model in OcrEngine.Models)
    {
        var sw = Stopwatch.StartNew();
        await engine.TrySwitchAsync(model, true, null, CancellationToken.None);
        var doc = engine.Recognize(image, CancellationToken.None);
        Console.WriteLine($"[{model.Id}] {model.Name}（{model.Summary}）首次加载+识别 {sw.ElapsedMilliseconds} ms，识别 {doc.Elapsed.TotalMilliseconds:F0} ms，{doc.LineCount} 行：{doc.Text.Replace("\n", " / ")}");
    }

    await engine.TrySwitchAsync(OcrEngine.Models[0], false, null, CancellationToken.None);
    var again = engine.Recognize(image, CancellationToken.None);
    Console.WriteLine($"[切回 tiny] 识别 {again.Elapsed.TotalMilliseconds:F0} ms，{again.LineCount} 行：{again.Text.Replace("\n", " / ")}");
    await engine.DisposeAsync();
    return 0;
}

if (args.Length >= 1 && args[0] == "--variants")
{
    // 渲染 A/B/C/D 四版布局原型（深色 + 浅色），输出 PNG 供挑选；不涉及识别引擎。
    var outDir = args.Length >= 2 ? args[1] : @"C:\Users\PC\Desktop\XTools.Plugins\_smoke\variants";
    var previewPath = args.Length >= 3 ? args[2] : samplePath;
    Directory.CreateDirectory(outDir);
    var builder = AppBuilder.Configure<ProbeApp>()
        .UsePlatformDetect()
        .LogToTrace();
    builder.AfterSetup(async _ =>
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
            {
                life.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }

            using var preview = new Bitmap(previewPath);
            foreach (var dark in new[] { true, false })
            {
                if (Application.Current is { } app)
                {
                    app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                    // 宿主 ThemeService 会把强调色写成设置里的蓝（浅色 #0067C0 / 深色 #4CC2FF），预览保持一致。
                    // The host ThemeService writes the configured blue accent (light #0067C0 / dark #4CC2FF); mirror it in previews.
                    if (app.Styles.OfType<FluentAvalonia.Styling.FluentAvaloniaTheme>().FirstOrDefault() is { } fluent)
                    {
                        // 与宿主 ThemeService 一致：CustomAccentColor 写入强调色源值，由 FluentAvalonia 按主题派生深浅变体。
                        // Same as host ThemeService: CustomAccentColor receives the source accent; FluentAvalonia derives light/dark shades.
                        fluent.CustomAccentColor = Avalonia.Media.Color.Parse("#0067C0");
                    }
                }

                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                var palette = new OcrPalette(dark);
                foreach (var key in new[] { "A", "B", "C", "D" })
                {
                    var window = new Window
                    {
                        Width = 760,
                        SizeToContent = SizeToContent.Height,
                        CanResize = false,
                        ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Position = new PixelPoint(40, 40),
                        Background = palette.Page,
                        Content = OcrVariants.Build(key, palette, preview),
                    };
                    window.Show();
                    await Task.Delay(500);
                    var width = (int)Math.Ceiling(window.Bounds.Width);
                    var height = (int)Math.Ceiling(window.Bounds.Height);
                    using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
                    bitmap.Render(window);
                    var file = Path.Combine(outDir, $"variant-{key}{(dark ? "-dark" : "-light")}.png");
                    using (var stream = File.Create(file))
                    {
                        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    }

                    Console.WriteLine($"saved {file} ({width}x{height})");
                    window.Close();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("variants failed: " + ex);
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    });
    builder.StartWithClassicDesktopLifetime([]);
    return 0;
}

if (args.Length >= 1 && args[0] == "--ui")
{
    // 用与“截图并识别”相同的 OcrResultWindow 展示识别结果，稍后截图保存，验证窗口模式的面板与输出格式。
    var imagePath = args.Length >= 2 ? args[1] : samplePath;
    var outputPath = args.Length >= 3 ? args[2] : @"C:\Users\PC\Desktop\XTools.Plugins\_smoke\ocr-result-window.png";
    var png = File.ReadAllBytes(imagePath);
    var builder = AppBuilder.Configure<ProbeApp>()
        .UsePlatformDetect()
        .LogToTrace();
    builder.AfterSetup(_ =>
    {
        var dispatcher = new ProbeDispatcher();
        var window = new OcrResultWindow(new ProbeContext(dispatcher), dispatcher, engine, OcrSource.FromBytes(png, "截图选区"), "capture-ocr");
        window.Show();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                var width = (int)Math.Ceiling(window.Bounds.Width);
                var height = (int)Math.Ceiling(window.Bounds.Height);
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
                bitmap.Render(window);
                using var stream = File.Create(outputPath);
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                Console.WriteLine($"saved {outputPath} ({width}x{height})");
            }
            catch (Exception ex)
            {
                Console.WriteLine("capture failed: " + ex);
            }

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
        };
        timer.Start();
    });
    builder.StartWithClassicDesktopLifetime([]);
    return 0;
}

// 1) 已有图片识别（对应“文字识别”命令的图片来源）。
var total = Stopwatch.StartNew();
var source = OcrSource.FromInput(LauncherInput.FromImage(string.Empty, samplePath));
if (source is null)
{
    Console.WriteLine("source = null (not an image file)");
    return 1;
}

Console.WriteLine($"source: {source.DisplayName}");
using (var bitmap = ImageDecoder.Load(source))
{
    var image = ImageDecoder.ToBgra32(bitmap);
    Console.WriteLine($"decoded: {image.Width}x{image.Height}, {total.ElapsedMilliseconds} ms");
    var doc = engine.Recognize(image, CancellationToken.None);
    Console.WriteLine($"recognize: {doc.Elapsed.TotalMilliseconds:F0} ms, boxes={doc.DetectedCount}, lines={doc.LineCount}");
    Console.WriteLine("--- text ---");
    Console.WriteLine(doc.Text);
    Console.WriteLine("--- single line ---");
    Console.WriteLine(doc.SingleLineText);
}

// 2) 截图并识别管线：把整屏快照裁剪到选区（ImageCodec.Crop），再以 PNG 字节走 OcrSource.FromBytes 识别。
var frozen = File.ReadAllBytes(samplePath);
var region = new System.Drawing.Rectangle(30, 40, 660, 90); // 仅包含第一行文字
byte[] croppedPng;
using (var full = ImageCodec.DecodePng(frozen))
using (var cropped = ImageCodec.Crop(full, region))
{
    croppedPng = ImageCodec.EncodePng(cropped);
}

var croppedSource = OcrSource.FromBytes(croppedPng, "截图选区");
Console.WriteLine($"cropped: {region.Width}x{region.Height}, {croppedPng.Length} bytes, source={croppedSource.DisplayName}");
using (var bitmap = ImageDecoder.Load(croppedSource))
{
    var image = ImageDecoder.ToBgra32(bitmap);
    var doc = engine.Recognize(image, CancellationToken.None);
    Console.WriteLine($"cropped recognize: {doc.Elapsed.TotalMilliseconds:F0} ms, lines={doc.LineCount}");
    Console.WriteLine(doc.Text);
}

// 3) 结果窗口的“复制文本”走 ClipboardText：写入剪贴板后由外部读取核对。
var copied = ClipboardText.TrySet("XTools 识别结果复制测试 123");
Console.WriteLine($"clipboard text set: {copied}");

await engine.DisposeAsync();
return 0;

sealed class ProbeApp : Application
{
    public override void Initialize()
    {
        // 与宿主 App.axaml 一致：FluentAvalonia（WinUI 风格控件）+ 同一套主题令牌，预览才和真实启动器一致。
        // Mirrors the host App.axaml: FluentAvalonia (WinUI-style controls) + identical theme tokens, so previews match the real launcher.
        var fluent = new FluentAvalonia.Styling.FluentAvaloniaTheme
        {
            PreferSystemTheme = false,
            PreferUserAccentColor = false,
            // 与宿主 ThemeService 一致：CustomAccentColor 写入强调色源值，由 FluentAvalonia 按主题派生深浅变体。
            // Same as host ThemeService: CustomAccentColor receives the source accent; FluentAvalonia derives light/dark shades.
            CustomAccentColor = Avalonia.Media.Color.Parse("#0067C0"),
        };
        Styles.Add(fluent);

        Resources["SymbolThemeFontFamily"] = new Avalonia.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        Resources.ThemeDictionaries[ThemeVariant.Light] = Tokens(
            "#F3F3F3", "#FBFBFB", "#E5E5E5", "#EBEBEB", "#5F5F5F", "#8A8A8A", "#0D000000", "#F3F3F3", "#E8E8E8",
            "#1A1A1A", "#0067C0", "#D6E8F7", "#005A9C", "#9D5D00", "#0F7B0F");
        Resources.ThemeDictionaries[ThemeVariant.Dark] = Tokens(
            "#202020", "#2B2B2B", "#373737", "#3A3A3A", "#BDBDBD", "#9A9A9A", "#14FFFFFF", "#333333", "#3D3D3D",
            "#FFFFFF", "#4CC2FF", "#1B3444", "#7FD5FF", "#FCE100", "#6CCB5F");
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    private static ResourceDictionary Tokens(
        string page, string card, string cardBorder, string divider, string secondary, string tertiary, string subtle,
        string well, string wellBorder, string primary, string accent, string accentSoft, string accentText, string warning, string success) => new()
    {
        ["XFPageBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(page)),
        ["XFCardBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(card)),
        ["XFCardBorderBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(cardBorder)),
        ["XFCardDividerBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(divider)),
        ["XFTextSecondaryBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(secondary)),
        ["XFTextTertiaryBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(tertiary)),
        ["XFSubtleFillBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(subtle)),
        ["XFWellBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(well)),
        ["XFWellBorderBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(wellBorder)),
        ["XToolsPrimaryTextBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(primary)),
        ["XToolsAccentBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(accent)),
        ["XToolsAccentSoftBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(accentSoft)),
        ["XToolsAccentTextBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(accentText)),
        ["XToolsWarningBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(warning)),
        ["XToolsSuccessBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(success)),
    };
}

sealed class ProbeDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);

    public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();
}

sealed class ProbeContext : IPluginContext
{
    public ProbeContext(IUiDispatcher dispatcher) => Dispatcher = dispatcher;

    public string PluginId => "screenshot";

    public string PluginDirectory => AppContext.BaseDirectory;

    public string DataDirectory => Path.Combine(Path.GetTempPath(), "XTools-OcrProbe");

    public IPluginStorage Storage { get; } = new MemoryStorage();

    public IPluginLogger Log { get; } = new ConsoleLog();

    public Version HostVersion => new(1, 0, 0);

    public IUiDispatcher Dispatcher { get; }

    private sealed class MemoryStorage : IPluginStorage
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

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
}

sealed class ConsoleLog : IPluginLogger
{
    public void Debug(string message) => Console.WriteLine($"[DBG] {message}");
    public void Info(string message) => Console.WriteLine($"[INF] {message}");
    public void Warn(string message) => Console.WriteLine($"[WRN] {message}");
    public void Error(string message, Exception? exception = null) => Console.WriteLine($"[ERR] {message} {exception}");
}
