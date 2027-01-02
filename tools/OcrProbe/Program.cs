using System.Diagnostics;
using System.Text;
using Screenshot.Capture;
using Screenshot.Ocr;
using Screenshot.Views;
using Screenshot.Translation;
using ScreenshotProbeShared;
using XTools.Contracts;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length >= 1 && args[0] == "--models")
{
    return await RunModelMatrixAsync(args.Length >= 2 ? args[1] : null);
}

var outDir = Path.Combine(AppContext.BaseDirectory, "shots");
if (args.Length >= 2 && args[0] == "--out") outDir = args[1];
else if (args.Length >= 1) outDir = args[0];
Directory.CreateDirectory(outDir);

try
{
    UiPump.RunAsync(() => RunUiSmokeAsync(outDir));
    Console.WriteLine("OcrProbe UI smoke ALL PASSED");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("OcrProbe FAILED: " + ex);
    return 1;
}

static async Task<int> RunModelMatrixAsync(string? imagePath)
{
    var context = new ProbePluginContext(UiPump.Dispatcher);
    await using var engine = new OcrEngine(context);
    imagePath ??= CreateSampleFile(Path.Combine(context.DataDirectory, "ocr-sample.png"));
    var src = OcrSource.FromInput(LauncherInput.FromImage(string.Empty, imagePath));
    if (src is null) { Console.WriteLine("source = null"); return 1; }

    using var bitmap = ImageDecoder.Load(src);
    var image = ImageDecoder.ToBgra32(bitmap);
    foreach (var model in OcrEngine.Models)
    {
        var sw = Stopwatch.StartNew();
        await engine.TrySwitchAsync(model, true, null, CancellationToken.None);
        var doc = engine.Recognize(image, CancellationToken.None);
        Console.WriteLine($"[{model.Id}] {model.Name} first load+ocr {sw.ElapsedMilliseconds} ms, ocr {doc.Elapsed.TotalMilliseconds:F0} ms, {doc.LineCount} lines: {doc.Text.Replace("\n", " / ")}");
    }

    await engine.TrySwitchAsync(OcrEngine.Models[0], false, null, CancellationToken.None);
    var again = engine.Recognize(image, CancellationToken.None);
    Console.WriteLine($"[back to tiny] ocr {again.Elapsed.TotalMilliseconds:F0} ms, {again.LineCount} lines: {again.Text.Replace("\n", " / ")}");
    return 0;
}

static async Task RunUiSmokeAsync(string outDir)
{
    var context = new ProbePluginContext(UiPump.Dispatcher);
    await using var engine = new OcrEngine(context);

    // 1. Empty OCR panel state + model dialog via real DOM click.
    var layoutContext = new ProbeLayoutContext(context, "recognize");
    await using (var emptyLayout = new OcrPanelLayout(layoutContext, engine, null))
    using (var host = new AwaProbeHost(980, 560, dark: true))
    {
        host.MountLayout(emptyLayout);
        TestAssert.That(host.OneOrNull("ocr-root") is not null, "OCR root missing.");
        TestAssert.That(host.ByClass("ocr-model-btn").Count == 3, "Expected 3 model buttons in DOM.");
        TestAssert.That(host.OneOrNull("ocr-zoom-tools") is null, "Zoom controls require an image.");
        emptyLayout.ShowActionWarning("Probe warning banner");
        host.PumpFrames();
        TestAssert.That(emptyLayout.View.StatusText == "Probe warning banner", "ShowActionWarning did not update status text.");
        host.SaveScreenshot(Path.Combine(outDir, "screenshot-ocr-empty.png"));

        host.Host.Root.Input.DispatchClick(host.ByClass("ocr-model-btn").Skip(1).First());
        host.PumpFrames();
        TestAssert.That(emptyLayout.View.ModelDialog.Visible && host.OneOrNull("md-backdrop") is not null, "Clicking small model did not open model dialog.");
        host.ClickClass("md-cancel-btn");
        TestAssert.That(!emptyLayout.View.ModelDialog.Visible, "Cancel model button in OCR panel failed.");
        Console.WriteLine("PASS OCR empty state, model picker DOM dialog and warning banner");
    }

    // 2. Real bundled Tiny model recognition through OcrPanelLayout and TextArea output.
    var samplePath = CreateSampleFile(Path.Combine(context.DataDirectory, "ocr-sample.png"));
    var source = OcrSource.FromBytes(File.ReadAllBytes(samplePath), "probe-sample.png");
    var ocrContext = new ProbeLayoutContext(context, "recognize");
    await using (var ocrLayout = new OcrPanelLayout(ocrContext, engine, source))
    using (var host = new AwaProbeHost(980, 560, dark: true))
    {
        host.MountLayout(ocrLayout);
        await TestAssert.WaitUntilAsync(() => ocrLayout.View.OutputText.Trim().Length > 0 || (ocrLayout.View.HasActions && ocrLayout.View.StatusText.Length > 0), 90000, "OCR recognition finished");
        host.PumpFrames();
        TestAssert.That(host.OneOrNull("ocr-zoom-tools") is not null, "Missing image zoom controls.");
        var outputText = ocrLayout.View.OutputText;
        Console.WriteLine("OCR panel output: " + outputText.Replace("\n", " / "));
        TestAssert.That(outputText.Trim().Length > 0, "OCR produced no text for sample image: status=" + ocrLayout.View.StatusText);
        host.SaveScreenshot(Path.Combine(outDir, "screenshot-ocr-result.png"));
        var well = host.One("ocr-output-well");
        var scroll = well.ScrollController;
        TestAssert.That(scroll.MaxOffset.Y == 0, "Short results should fit without scrolling.");
        ocrLayout.View.SetOutputTextForTest(string.Join("\n", Enumerable.Range(1, 70).Select(i => $"OCR line {i}")));
        host.PumpFrames();
        TestAssert.That(scroll.MaxOffset.Y > 0 && well.BoundingRect.Bottom <= host.One("ocr-actions").BoundingRect.Y,
            "Long results must scroll above the action bar.");
        var window = (AwAUI.Headless.HeadlessWindow)host.Host.Window;
        window.WheelNotches(new AwAUI.Point(well.BoundingRect.X + 40, well.BoundingRect.Y + 40), 3);
        UiPump.PumpFor(230, () => host.Host.RunFrame());
        TestAssert.That(scroll.OffsetY > 0, "The wheel should scroll over the result text.");
        await scroll.ScrollTo(0, scroll.MaxOffset.Y);
        host.PumpFrames();
        host.SaveScreenshot(Path.Combine(outDir, "screenshot-ocr-scrolled.png"));
        ocrLayout.View.RestoreOriginal();
        host.PumpFrames();
        TestAssert.That(scroll.MaxOffset.Y == 0 && scroll.OffsetY == 0, "Restoring short results must reset scrolling.");
        Console.WriteLine("PASS OcrPanelLayout real Tiny model recognition and AwAUI TextArea output");
    }

    // 3. Translate panel idle DOM + search-box input bridge + close action.
    using var pool = new Screenshot.Translation.TranslationPool(context.Storage);
    await using var engine2 = new OcrEngine(context);
    var tctx = new ProbeLayoutContext(context, "translate");
    await using (var tLayout = new Screenshot.Views.TranslatePanelLayout(tctx, pool, engine2, new ParsedInput(string.Empty, null, null), null))
    using (var host = new AwaProbeHost(980, 560, dark: false))
    {
        host.MountLayout(tLayout);
        TestAssert.That(host.OneOrNull("tr-input") is not null && host.OneOrNull("tr-provider-combo") is not null, "Translate panel controls missing.");
        tLayout.OnSearchTextChanged("Hello from probe");
        host.PumpFrames();
        TestAssert.That(tLayout.View.InputText == "Hello from probe", "Search text bridge did not populate input.");
        tLayout.OnSearchTextChanged("");
        host.PumpFrames();
        host.SaveScreenshot(Path.Combine(outDir, "screenshot-translate-idle.png"));
        host.ClickClass("tr-close-btn");
        TestAssert.That(tctx.ClosedWith is not null, "Translate close button did not call context.Close.");
        Console.WriteLine("PASS TranslatePanelLayout DOM render, search text bridge and close action");
    }

    // 4. Image crop and PNG encode roundtrip.
    using var decoded = ImageCodec.DecodePng(File.ReadAllBytes(samplePath));
    using var cropped = ImageCodec.Crop(decoded, new System.Drawing.Rectangle(30, 40, 420, 120));
    var pngBytes = ImageCodec.EncodePng(cropped);
    TestAssert.That(pngBytes.Length > 100 && OcrSource.FromBytes(pngBytes, "crop") is not null, "Crop/encode roundtrip failed.");
    Console.WriteLine("PASS ImageCodec crop/encode roundtrip");
}

static string CreateSampleFile(string path)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using var bmp = new System.Drawing.Bitmap(720, 220, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
    using (var g = System.Drawing.Graphics.FromImage(bmp))
    {
        g.Clear(System.Drawing.Color.White);
        using var font = new System.Drawing.Font("Segoe UI", 36, System.Drawing.FontStyle.Bold);
        using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.Black);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.DrawString("XTools OCR 12345", font, brush, 28, 40);
        g.DrawString("Hello World", font, brush, 28, 120);
    }
    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    return path;
}
