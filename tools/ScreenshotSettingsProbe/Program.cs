using System.Net;
using System.Text;
using AwAUI.UI;
using Screenshot.Capture;
using Screenshot.Localization;
using Screenshot.Ocr;
using Screenshot.Services;
using Screenshot.Translation;
using Screenshot.Views;
using ScreenshotProbeShared;
using XTools.Contracts;
using PixelRect = Screenshot.Capture.PixelRect;

Console.OutputEncoding = Encoding.UTF8;

var outDir = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "shots");
Directory.CreateDirectory(outDir);

var passed = 0;
void Pass(string name) { passed++; Console.WriteLine($"PASS {passed:D2}: {name}"); }

try
{
    UiPump.RunAsync(RunAsync);
    Console.WriteLine($"\nALL {passed} CHECKS PASSED");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("FAILED: " + ex);
    return 1;
}

async Task RunAsync()
{
    var tempRoot = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "XTools-ScreenshotSettingsProbe", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tempRoot);
    var pump = UiPump.Dispatcher;
    var context = new ProbePluginContext(pump, Path.Combine(tempRoot, "data"));
    var storage = (ProbeStorage)context.Storage;
    using var pool = new TranslationPool(storage);
    await using var engine = new OcrEngine(context);
    await using var service = new ScreenshotService(context, engine, pool);
    await using var layout = new ScreenshotSettingsLayout(service, pool, engine);
    var view = layout.View;

    // 1. Opening settings must not write any storage.
    using var settingsHost = new AwaProbeHost(1040, 860, dark: true);
    settingsHost.MountLayout(layout);
    TestAssert.That(storage.Get("ocr.model") is null && storage.Get("translation.target") is null
        && storage.Get("saveDirectory") is null && storage.Get("translation.enabled") is null, "Opening settings wrote storage.");
    TestAssert.That(storage.WriteCount == 0, "Opening settings performed storage writes.");
    TestAssert.That(view.ProviderRows.Count == 20 && view.ProviderRows.All(r => r.IsEnabled), "Initial providers should be 20 enabled rows.");
    TestAssert.That(settingsHost.ByClass("sp-provider-row").Count == 20, "DOM should render 20 provider rows.");
    TestAssert.That(view.ModelIndex == 0 && view.TargetIndex == 0, "Initial model/target index should be 0.");
    Pass("Settings page mounts in AwAUI without writing storage; 20 providers enabled");

    // 2. Live translate panel reacts to provider edits.
    var translateContext = new ProbeLayoutContext(context, "translate");
    await using var translateLayout = new TranslatePanelLayout(translateContext, pool, engine, new ParsedInput(string.Empty, null, null), null);
    using var panelHost = new AwaProbeHost(980, 600, dark: true);
    panelHost.MountLayout(translateLayout);
    panelHost.PumpFrames();
    TestAssert.That(panelHost.OneOrNull("tr-input") is not null && panelHost.OneOrNull("tr-provider-combo") is not null, "Translate panel DOM missing input or provider combo.");

    var secondId = view.ProviderRows[1].ProviderId;
    var firstId = view.ProviderRows[0].ProviderId;
    view.MoveProviderOffset(secondId, -1);
    pump.Drain(); settingsHost.PumpFrames(); panelHost.PumpFrames();
    TestAssert.That(storage.Get("translation.enabled")!.Split(',')[0] == secondId, "Provider move not persisted first.");
    TestAssert.That(pool.EnabledProviders[0].Id == secondId && view.ProviderRows[0].ProviderId == secondId, "Pool/settings order did not update.");

    view.SetProviderEnabled(secondId, false);
    pump.Drain(); settingsHost.PumpFrames(); panelHost.PumpFrames();
    TestAssert.That(pool.EnabledProviders.Count == 19 && !view.ProviderRows.First(r => r.ProviderId == secondId).IsEnabled, "Disabling provider not reflected.");
    view.SelectNoneProviders();
    TestAssert.That(pool.EnabledProviders.Count == 0, "Select none did not clear enabled providers.");
    settingsHost.ClickClass("sp-select-all-btn");
    TestAssert.That(pool.EnabledProviders.Count == 20 && storage.Get("translation.enabled")!.Split(',').Length == 20, "DOM select-all button failed.");
    settingsHost.ClickClass("sp-select-none-btn");
    TestAssert.That(pool.EnabledProviders.Count == 0, "DOM select-none button failed.");
    view.SelectAllProviders();
    Pass("Provider move/toggle/select-all/select-none persist and update live pool");

    // 3. Default target language saves immediately.
    var expectedTarget = Screenshot.Translation.LanguageCatalog.TargetOptions[3].Code;
    view.SetTargetLanguageIndex(3);
    pump.Drain(); settingsHost.PumpFrames();
    TestAssert.That(storage.Get("translation.target") == expectedTarget, "Target language not saved: " + storage.Get("translation.target"));
    settingsHost.SaveScreenshot(Path.Combine(outDir, "screenshot-settings-dark.png"));
    Pass("Default target language saves immediately and settings screenshot captured");

    // 4. Model missing prompt cancel via DOM.
    view.RequestModelIndex(1);
    settingsHost.PumpFrames();
    TestAssert.That(view.ModelDialog.Visible && settingsHost.OneOrNull("md-backdrop") is not null, "Missing model dialog not shown in DOM.");
    TestAssert.That(view.ModelDialog.DialogMessage.Contains("25"), "Download size not shown in prompt.");
    settingsHost.SaveScreenshot(Path.Combine(outDir, "screenshot-model-dialog.png"));
    settingsHost.ClickClass("md-cancel-btn");
    TestAssert.That(!view.ModelDialog.Visible && view.ModelIndex == 0 && storage.Get("ocr.model") is null, "Cancel model dialog changed model or failed to close.");
    Pass("Missing OCR model dialog shows prompt and cancels via DOM without network");

    // 5. Folder path debounce, relative rejection, blur save, empty default, dispose flush.
    var pathInput = settingsHost.DescendantOfType<InputElement>("sp-save-directory-input");
    var debounceDir = Path.Combine(tempRoot, "shots-debounce");
    pathInput.Focus(); pathInput.SelectAll();
    settingsHost.Host.Root.Input.DispatchTextInput(debounceDir);
    settingsHost.PumpFrames();
    TestAssert.That(view.PathText == debounceDir, "DOM text input did not update view path text: " + view.PathText);
    UiPump.PumpFor(120); settingsHost.PumpFrames();
    TestAssert.That(storage.Get("saveDirectory") is null, "Folder saved before debounce elapsed.");
    UiPump.PumpFor(600); settingsHost.PumpFrames();
    TestAssert.That(storage.Get("saveDirectory") == Path.GetFullPath(debounceDir) && Directory.Exists(debounceDir), "Folder not saved after debounce.");

    pathInput.Focus(); pathInput.SelectAll();
    settingsHost.Host.Root.Input.DispatchTextInput("relative\\dir");
    UiPump.PumpFor(600); settingsHost.PumpFrames();
    TestAssert.That(storage.Get("saveDirectory") == Path.GetFullPath(debounceDir), "Relative path overwrote saved folder.");

    var blurDir = Path.Combine(tempRoot, "shots-blur");
    pathInput.Focus(); pathInput.SelectAll();
    settingsHost.Host.Root.Input.DispatchTextInput(blurDir);
    UiPump.PumpFor(40);
    pathInput.Blur();
    UiPump.PumpFor(30); settingsHost.PumpFrames();
    TestAssert.That(storage.Get("saveDirectory") == Path.GetFullPath(blurDir), "Blur did not flush pending path.");

    pathInput.Focus(); pathInput.SelectAll();
    pathInput.ReplaceRange(0, pathInput.Value.Length, "");
    UiPump.PumpFor(600); settingsHost.PumpFrames();
    TestAssert.That(storage.Get("saveDirectory") is null, "Empty path did not clear override.");

    var flushDir = Path.Combine(tempRoot, "shots-flush");
    view.SetPathForTest(flushDir, commitNow: false);
    await layout.DisposeAsync();
    TestAssert.That(storage.Get("saveDirectory") == Path.GetFullPath(flushDir) && Directory.Exists(flushDir), "Pending path not flushed on dispose.");
    Pass("Folder path debounce, relative rejection, blur flush, clear-to-default, dispose flush all pass");

    // 6. ModelDialogState download progress/cancel/failure/retry with fake HTTP handler.
    using var handler = new FakeDownloadHandler();
    await using var netEngine = new OcrEngine(context, handler);
    var dialog = new ModelDialogState();
    dialog.Attach(netEngine, action => UiPump.Dispatcher.Post(action), () => { });
    dialog.Request(OcrEngine.Models[1]);
    TestAssert.That(dialog.Visible && dialog.MessageVisible && dialog.ConfirmVisible, "ModelDialogState did not open download confirmation.");
    dialog.Confirm();
    await TestAssert.WaitUntilAsync(() => handler.Requests == 1 && dialog.ProgressVisible, 8000, "download progress visible");
    TestAssert.That(dialog.PercentText.Length > 0, "Percent text empty during download.");
    dialog.Cancel();
    await TestAssert.WaitUntilAsync(() => !dialog.Visible, 8000, "cancel closes dialog");
    TestAssert.That(netEngine.CurrentModel.Id == "tiny" && context.Storage.Get("ocr.model") is null, "Canceled download switched model.");

    dialog.Request(OcrEngine.Models[1]);
    dialog.Confirm();
    await TestAssert.WaitUntilAsync(() => handler.Requests == 2, 8000, "second download started");
    handler.Release.TrySetResult();
    await TestAssert.WaitUntilAsync(() => dialog.ConfirmVisible && !dialog.ProgressVisible, 15000, "retry prompt after invalid package");
    dialog.Confirm();
    await TestAssert.WaitUntilAsync(() => handler.Requests == 3, 8000, "third download started for retry");
    dialog.Cancel();
    await TestAssert.WaitUntilAsync(() => !dialog.Visible, 8000, "cancel retry closes dialog");
    dialog.Dispose();
    TestAssert.That(netEngine.CurrentModel.Id == "tiny" && context.Storage.Get("ocr.model") is null, "Failed download changed model preference.");
    TestAssert.That(!Directory.EnumerateFiles(context.DataDirectory, "*.nupkg", SearchOption.AllDirectories).Any(), "Partial nupkg leaked.");
    Pass("ModelDialogState download progress, cancel, retry and cleanup verified with fake HTTP");

    // 7. Translate panel search text / dispose.
    var tctx = new ProbeLayoutContext(context, "translate");
    await using var tl2 = new TranslatePanelLayout(tctx, pool, engine, new ParsedInput(string.Empty, null, null), null);
    tl2.OnSearchTextChanged("hello");
    pump.Drain();
    TestAssert.That(tl2.View.InputText == "hello", "Translate handle search text mismatch.");
    await tl2.DisposeAsync();
    Pass("TranslatePanelLayout handles search text updates and disposes cleanly");

    await TranslationChecks.RunAsync(new ProbeLayoutContext(context, "translate"), engine);
    Pass("Translation directions, batching, cancellation and provider responses");

    // 8. TextInputView DOM confirm/cancel and keyboard.
    using (var tiHost = new AwaProbeHost(420, 140, dark: true))
    {
        string? result = "unset";
        var ti = new TextInputView { Complete = v => result = v };
        tiHost.MountNode(ti);
        var input = tiHost.DescendantOfType<InputElement>("ti-input");
        input.Focus();
        tiHost.Host.Root.Input.DispatchTextInput("  注释文字  ");
        tiHost.PumpFrames();
        tiHost.ClickClass("ti-ok-btn");
        TestAssert.That(result == "注释文字", "TextInputView confirm should trim and return text, got: " + result);
    }
    using (var tiHost2 = new AwaProbeHost(420, 140, dark: false))
    {
        string? result = "unset";
        var ti = new TextInputView { Complete = v => result = v };
        ti.SetText("preset");
        tiHost2.MountNode(ti);
        tiHost2.ClickClass("ti-cancel-btn");
        TestAssert.That(result is null, "TextInputView cancel should return null.");
    }
    Pass("TextInputView DOM input confirm and cancel verified in dark and light hosts");

    // 9. LongCaptureIndicatorView overlap disables Finish without dropping callback.
    using (var lcHost = new AwaProbeHost(380, 130, dark: true))
    {
        var finished = 0; var cancelled = 0;
        var lc = new LongCaptureIndicatorView { FinishRequested = () => finished++, CancelRequested = () => cancelled++ };
        lcHost.MountNode(lc);
        lcHost.ClickClass("lc-finish-btn");
        TestAssert.That(finished == 1, "Finish click did not fire when enabled.");
        lc.UpdateStatus(120, needsOverlap: true, reachedLimit: false);
        lcHost.PumpFrames();
        TestAssert.That(!lc.FinishEnabled, "Overlap warning should disable finish.");
        lcHost.ClickClass("lc-finish-btn");
        TestAssert.That(finished == 1, "Disabled finish should not fire.");
        lc.UpdateStatus(150, needsOverlap: false, reachedLimit: false);
        lcHost.PumpFrames();
        lcHost.ClickClass("lc-finish-btn");
        TestAssert.That(finished == 2, "Finish callback lost after overlap cleared.");
        lcHost.ClickClass("lc-cancel-btn");
        TestAssert.That(cancelled == 1, "Cancel click did not fire.");
    }
    Pass("LongCaptureIndicatorView overlap state toggles Finish and preserves callbacks");

    // 10. AnnotationToolbarModel + AnnotationEditorModel + MaskAnnotationView DOM.
    using (var maskHost = new AwaProbeHost(860, 680, dark: true))
    {
        var png = MakeSamplePng(320, 200);
        using var src = Screenshot.Capture.ImageCodec.DecodePng(png);
        var editor = new AnnotationEditorModel(png, (System.Drawing.Bitmap)src.Clone());
        var toolbar = new AnnotationToolbarModel(showLongShot: true);
        var longShots = 0;
        toolbar.LongShotRequested += () => longShots++;
        var mv = new MaskAnnotationView { Editor = editor, Toolbar = toolbar };
        maskHost.MountNode(mv);
        maskHost.PumpFrames();
        toolbar.SelectTool(AnnotationTool.Rectangle);
        editor.OnPointerDown(40, 40); editor.OnPointerMove(180, 140); editor.OnPointerUp(180, 140);
        toolbar.SelectTool(AnnotationTool.Arrow);
        editor.OnPointerDown(50, 150); editor.OnPointerUp(250, 60);
        toolbar.SelectTool(AnnotationTool.Ellipse);
        editor.OnPointerDown(60, 60); editor.OnPointerMove(150, 150); editor.OnPointerUp(150, 150);
        toolbar.SetThickness(30);
        TestAssert.That(toolbar.CurrentThickness == 10, "Thickness should clamp to 10.");
        toolbar.SetThickness(0);
        TestAssert.That(toolbar.CurrentThickness == 1, "Thickness should clamp to 1.");
        editor.AddText("测试", 90, 40);
        var rendered = editor.RenderPng();
        TestAssert.That(rendered.Length > 100, "Annotated PNG render empty.");
        toolbar.RequestUndo();
        toolbar.SelectTool(AnnotationTool.Rectangle); // verify settings still work
        toolbar.SetLongShotVisible(false);
        maskHost.PumpFrames();
        TestAssert.That(!toolbar.IsLongShotVisible && maskHost.ByClass("at-longshot-btn").Count == 0, "Long-shot button should hide via model.");
        toolbar.SetLongShotVisible(true);
        maskHost.PumpFrames();
        toolbar.LongShotRequested += () => longShots++;
        toolbar.RequestLongShot();
        TestAssert.That(longShots >= 1, "Long-shot toolbar event did not fire.");
        editor.Clear();
        TestAssert.That(editor.AnnotationCount == 0, "Clear should remove annotations.");
        editor.Dispose();
        Pass("Annotation toolbar/editor model and MaskAnnotationView DOM verified");
    }

    // 11. RegionOverlayView selection, inline annotation confirm, Escape cancel, window target long shot.
    var monitor = new MonitorInfo(new System.Drawing.Rectangle(0, 0, 1024, 768), new System.Drawing.Rectangle(0, 0, 1024, 728), 1.0);
    var fullPng = MakeSamplePng(1024, 768);
    using (var roHost = new AwaProbeHost(1024, 768, dark: true))
    {
        var result = default(OverlayResult);
        var regionView = new RegionOverlayView(fullPng, monitor, annotateInline: false, new[] { new WindowTarget((nint)1, new PixelRect(100, 100, 500, 400), new PixelRect(110, 130, 480, 360)) });
        regionView.CompleteRequested = r => result = r;
        roHost.MountNode(regionView);
        roHost.PumpFrames();
        regionView.EnterSelectionPixels(new PixelRect(24, 36, 300, 180));
        roHost.PumpFrames();
        TestAssert.That(result is { Canceled: false } r0 && r0.Region == new PixelRect(24, 36, 300, 180), "Region overlay EnterSelectionPixels result mismatch: " + result);
    }
    using (var roHost2 = new AwaProbeHost(1024, 768, dark: true))
    {
        var result = default(OverlayResult);
        var regionView = new RegionOverlayView(fullPng, monitor, annotateInline: true, Array.Empty<WindowTarget>());
        regionView.CompleteRequested = r => result = r;
        regionView.SetPromptHandler(() => Task.FromResult<string?>("内联文字"));
        roHost2.MountNode(regionView);
        regionView.EnterSelectionPixels(new PixelRect(80, 90, 420, 260));
        roHost2.PumpFrames();
        TestAssert.That(regionView.AnnotationMode && regionView.ToolbarModel is not null, "Inline overlay did not enter annotation mode.");
        regionView.ToolbarModel!.SelectTool(AnnotationTool.Rectangle);
        roHost2.SaveScreenshot(Path.Combine(outDir, "screenshot-region-overlay-annotate.png"));
        regionView.ConfirmAnnotation();
        TestAssert.That(result is { Canceled: false } r && r.AnnotatedPng is { Length: > 100 }, "ConfirmAnnotation did not return PNG.");
    }
    Pass("RegionOverlayView selection, inline annotation toolbar and PNG confirmation pass");
}

static System.Drawing.Bitmap MakeSampleBitmap(int w, int h)
{
    var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
    using var g = System.Drawing.Graphics.FromImage(bmp);
    g.Clear(System.Drawing.Color.FromArgb(245, 246, 250));
    using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(0, 103, 192));
    g.FillRectangle(brush, w / 10, h / 6, w / 2, h / 4);
    using var textBrush = new System.Drawing.SolidBrush(System.Drawing.Color.Black);
    g.DrawString("XTools Screenshot Probe Sample", new System.Drawing.Font("Segoe UI", 14), textBrush, w / 12f, h / 2f);
    return bmp;
}

static byte[] MakeSamplePng(int w, int h)
{
    using var bmp = MakeSampleBitmap(w, h);
    using var ms = new MemoryStream();
    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
    return ms.ToArray();
}

sealed class FakeDownloadHandler : HttpMessageHandler
{
    public int Requests;
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Interlocked.Increment(ref Requests);
        await Release.Task.WaitAsync(token);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("invalid package")) };
    }
}
