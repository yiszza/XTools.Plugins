using System.Net;
using System.Text;
using AwAUI.Headless;
using AwAUI.Platform;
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
        using var editor = new AnnotationEditorModel(png, (System.Drawing.Bitmap)src.Clone());
        var toolbar = new AnnotationToolbarModel(editor, showLongShot: true);
        var longShots = 0;
        toolbar.LongShotRequested += () => longShots++;
        var mv = new MaskAnnotationView { Editor = editor, Toolbar = toolbar };
        maskHost.MountNode(mv);
        var canvas = maskHost.One("ac-canvas").BoundingRect;
        TestAssert.That(canvas.Height > 0 && canvas == maskHost.One("ma-canvas-host").BoundingRect &&
            canvas.Bottom <= maskHost.One("at-stack").BoundingRect.Y, "Standalone canvas must fill the area above the toolbar.");
        TestAssert.That(maskHost.One("at-undo-btn").IsDisabled && maskHost.One("at-clear-btn").IsDisabled,
            "An empty document must disable history actions.");
        toolbar.SelectTool(AnnotationTool.Rectangle);
        editor.OnPointerDown(40, 40); editor.OnPointerMove(180, 140); editor.OnPointerUp(180, 140);
        toolbar.SelectTool(AnnotationTool.Arrow);
        editor.OnPointerDown(50, 150); editor.OnPointerUp(250, 60);
        toolbar.SelectTool(AnnotationTool.Ellipse);
        editor.OnPointerDown(60, 60); editor.OnPointerMove(150, 150); editor.OnPointerUp(150, 150);
        toolbar.SetSize(30);
        TestAssert.That(toolbar.Size.Value == 10, "Thickness should clamp to 10.");
        toolbar.SetSize(0);
        TestAssert.That(toolbar.Size.Value == 1, "Thickness should clamp to 1.");
        editor.AddText("测试", 90, 40);
        var rendered = editor.RenderPng();
        TestAssert.That(rendered.Length > 100, "Annotated PNG render empty.");
        maskHost.PumpFrames();
        TestAssert.That(editor.AnnotationCount == 4 && !maskHost.One("at-undo-btn").IsDisabled, "Expected four undoable annotations.");
        maskHost.ClickClass("at-undo-btn");
        TestAssert.That(editor.AnnotationCount == 3, "Undo should remove the text annotation.");
        toolbar.SelectTool(AnnotationTool.Rectangle); // verify settings still work
        toolbar.SetLongShotVisible(false);
        maskHost.PumpFrames();
        TestAssert.That(!toolbar.IsLongShotVisible && maskHost.ByClass("at-longshot-btn").Count == 0, "Long-shot button should hide via model.");
        maskHost.SaveScreenshot(Path.Combine(outDir, "screenshot-mask-annotation.png"));
        toolbar.SetLongShotVisible(true);
        maskHost.PumpFrames();
        maskHost.ClickClass("at-longshot-btn");
        TestAssert.That(longShots == 1, "Long-shot toolbar event did not fire exactly once.");
        maskHost.ClickClass("at-clear-btn");
        TestAssert.That(editor.AnnotationCount == 0 && maskHost.One("at-clear-btn").IsDisabled, "Clear should remove annotations and disable itself.");
        toolbar.SelectTool(AnnotationTool.Text);
        toolbar.SetSize(12);
        editor.AddText("Sample", 10, 10);
        var smallText = editor.RenderPng();
        editor.Undo();
        toolbar.SetSize(48);
        editor.AddText("Sample", 10, 10);
        TestAssert.That(!editor.RenderPng().SequenceEqual(smallText), "Changing font size should change the exported text.");
        maskHost.Unmount();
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
        roHost.Unmount();
        regionView.DisposeView();
    }
    using (var roHost2 = new AwaProbeHost(1024, 768, dark: true))
    {
        var result = default(OverlayResult);
        var regionView = new RegionOverlayView(fullPng, monitor, annotateInline: true, Array.Empty<WindowTarget>());
        regionView.CompleteRequested = r => result = r;
        regionView.SetPromptHandler(() => Task.FromResult<string?>("内联文字"));
        roHost2.MountNode(regionView);
        var window = (HeadlessWindow)roHost2.Host.Window;
        void Pointer(RawPointerEventType type, int x, int y)
        {
            window.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1, new AwAUI.Point(x, y),
                type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
                type == RawPointerEventType.Up ? PointerButtons.None : PointerButtons.Left,
                KeyModifiers.None, TimeSpan.FromMilliseconds(Environment.TickCount64)));
            roHost2.PumpFrames();
        }
        void Click(int x, int y)
        {
            Pointer(RawPointerEventType.Down, x, y);
            Pointer(RawPointerEventType.Up, x, y);
        }
        void ClickElement(Element element)
        {
            var r = element.BoundingRect;
            Click((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
        }

        Pointer(RawPointerEventType.Down, 80, 90);
        Pointer(RawPointerEventType.Move, 500, 350);
        Pointer(RawPointerEventType.Up, 500, 350);
        TestAssert.That(regionView.AnnotationMode && regionView.ToolbarModel is not null, "Inline overlay did not enter annotation mode.");
        var tools = roHost2.ByClass("at-tool-btn");
        var toolbarBounds = roHost2.One("at-surface").BoundingRect;
        TestAssert.That(Math.Abs(toolbarBounds.Right - 500) < 1 && Math.Abs(toolbarBounds.Y - 358) < 1,
            "Toolbar should align with the selection's right edge, 8 DIP below it.");
        TestAssert.That(tools.Count == 12 && roHost2.ByClass("at-color-btn").Count == 6 &&
            roHost2.One("at-secondary").BoundingRect.Y > toolbarBounds.Bottom,
            "Expected separate tool and color rows.");
        // Inspect the displayed frame before taking a snapshot, which can force another paint.
        var original = window.Framebuffer!.GetPixel(200, 150);
        Pointer(RawPointerEventType.Down, 140, 150);
        Pointer(RawPointerEventType.Move, 340, 240);
        TestAssert.That(!window.Framebuffer.GetPixel(200, 150).Equals(original), "Draft missing from mask.");
        Pointer(RawPointerEventType.Up, 340, 240);
        TestAssert.That(!window.Framebuffer.GetPixel(200, 150).Equals(original), "Annotation missing from mask.");
        roHost2.Host.Root.Input.DispatchClick(tools[6]);
        roHost2.PumpFrames();
        TestAssert.That(window.Framebuffer.GetPixel(200, 150).Equals(original), "Undo did not repaint the mask.");
        TestAssert.That(tools[6].IsDisabled && tools[7].IsDisabled, "Undoing the last edit should disable both history actions.");
        var toolbar = regionView.ToolbarModel!;
        ClickElement(roHost2.ByClass("at-color-btn")[4]);
        TestAssert.That(toolbar.CurrentColor.ToArgb() == System.Drawing.Color.White.ToArgb() &&
            roHost2.ByClass("at-color-btn")[4].HasClass("is-selected"), "White should be selectable.");
        ClickElement(roHost2.One("aw-slider"));
        var stroke = toolbar.Size.Value;
        TestAssert.That(stroke is 5 or 6 && roHost2.One("at-stroke").BoundingRect.Height == stroke,
            $"Slider and stroke preview disagree ({stroke}).");
        ClickElement(tools[4]);
        TestAssert.That(toolbar.Size.Value == 24 && roHost2.OneOrNull("at-stroke") is null, "Text must have its own size.");
        ClickElement(roHost2.One("aw-slider"));
        TestAssert.That(toolbar.Size.Value == 36, $"Text slider should use the font size range ({toolbar.Size.Value}).");
        Click(140, 150);
        TestAssert.That(!tools[6].IsDisabled, "Text should enable undo.");
        window.TypeKey(PhysicalKey.KeyZ, KeyModifiers.Control);
        roHost2.PumpFrames();
        TestAssert.That(tools[6].IsDisabled, "Ctrl+Z should refresh toolbar history.");
        ClickElement(tools[5]);
        TestAssert.That(toolbar.Size.Value == 8 && roHost2.ByClass("at-color-btn").Count == 0 &&
            roHost2.ByClass("aw-slider").Count == 2, "Mosaic needs independent brush and block size controls.");
        ClickElement(roHost2.ByClass("aw-slider")[0]);
        TestAssert.That(toolbar.MosaicWidth.Value == 52 && toolbar.Size.Value == 8, "Brush width changed block size.");
        toolbar.SetMosaicWidth(36);
        toolbar.SetSize(24);
        roHost2.PumpFrames();
        var outsideStroke = window.Framebuffer.GetPixel(100, 240);
        var beforeStroke = window.Framebuffer.GetPixel(100, 150);
        Pointer(RawPointerEventType.Down, 90, 150);
        Pointer(RawPointerEventType.Move, 250, 150);
        var live = window.Framebuffer.GetPixel(100, 150);
        TestAssert.That(!live.Equals(beforeStroke), "Dragging must show the actual pixelation immediately.");
        Pointer(RawPointerEventType.Up, 250, 240);
        TestAssert.That(window.Framebuffer.GetPixel(100, 240).Equals(outsideStroke) &&
            window.Framebuffer.GetPixel(100, 150).Equals(live), "The bend filled its bounding box or changed after release.");
        byte[]? saved = null;
        regionView.SaveHandler = png => { saved = png; return Task.FromResult<string?>(null); };
        ClickElement(roHost2.One("at-save-btn"));
        // Image-aligned blocks start at screen x=80. The first block crosses the blue edge at x=102.
        using (var image = ImageCodec.DecodePng(saved!))
        {
            var pixel = image.GetPixel(20, 60);
            TestAssert.That(pixel == image.GetPixel(23, 60) && pixel != image.GetPixel(24, 60) &&
                live.Equals(AwAUI.Color.FromRgb(pixel.R, pixel.G, pixel.B)), "Mosaic preview and PNG must use identical pixels.");
        }
        ClickElement(tools[6]);
        TestAssert.That(tools[6].IsDisabled && window.Framebuffer.GetPixel(100, 150).Equals(beforeStroke),
            "The whole curved stroke must undo as a single action.");
        Click(100, 150);
        TestAssert.That(window.Framebuffer.GetPixel(100, 150).Equals(live), "Clicking should apply one round dab.");
        ClickElement(tools[7]);
        ClickElement(tools[4]);
        TestAssert.That(toolbar.Size.Value == 36 && roHost2.ByClass("at-color-btn")[4].HasClass("is-selected"),
            "Switching tools lost font size or color.");
        ClickElement(tools[2]);
        TestAssert.That(toolbar.CurrentTool == AnnotationTool.Arrow && toolbar.Size.Value == stroke, "Arrow must restore the stroke width.");
        ClickElement(roHost2.ByClass("at-color-btn")[0]);
        Pointer(RawPointerEventType.Down, 140, 280);
        Pointer(RawPointerEventType.Move, 360, 150);
        Pointer(RawPointerEventType.Up, 360, 150);
        roHost2.SaveScreenshot(Path.Combine(outDir, "screenshot-region-overlay-annotate.png"));
        using (var shot = roHost2.One("at-stack").CaptureSnapshot(2))
            AwAUI.Imaging.PngCodec.Save(shot!, Path.Combine(outDir, "screenshot-annotation-toolbar.png"));
        ClickElement(roHost2.One("at-confirm-btn"));
        TestAssert.That(result is { Canceled: false } r && r.AnnotatedPng is { Length: > 100 }, "ConfirmAnnotation did not return PNG.");
        roHost2.Unmount();
        regionView.DisposeView();
    }
    Pass("RegionOverlayView selection, inline annotation toolbar and PNG confirmation pass");

    MosaicChecks.Run(outDir);
    Pass("Mosaic brush footprint, layered preview, per-stroke undo, cancel and PNG pixels agree");

    using (var narrow = new AwaProbeHost(320, 480, dark: false))
    {
        var screen = new System.Drawing.Rectangle(0, 0, 640, 960);
        var regionView = new RegionOverlayView(MakeSamplePng(640, 960), new MonitorInfo(screen, screen, 2.0), annotateInline: true, []);
        narrow.MountNode(regionView);
        regionView.EnterSelectionPixels(new PixelRect(0, 600, 200, 360));
        narrow.PumpFrames();
        var panel = narrow.One("at-stack").BoundingRect;
        TestAssert.That(panel.X >= 8 && panel.Right <= 312 && panel.Bottom == 292 &&
            narrow.ByClass("at-tool-btn").Concat(narrow.ByClass("at-color-btn")).All(b =>
                b.BoundingRect.X >= panel.X && b.BoundingRect.Right <= panel.Right && b.BoundingRect.Bottom <= panel.Bottom),
            "Narrow toolbar should stay above a bottom-left selection and contain every button.");
        narrow.SaveScreenshot(Path.Combine(outDir, "screenshot-narrow.png"));
        Echoes.TranslationProvider.SetCulture(System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        narrow.Host.Root.Input.DispatchClick(narrow.ByClass("at-tool-btn")[4]);
        narrow.PumpFrames();
        TestAssert.That(narrow.One("aw-slider").AriaLabel == "Font size" && narrow.One("aw-slider").BoundingRect.Width > 60,
            "Compact font slider should fit the English label.");
        narrow.SaveScreenshot(Path.Combine(outDir, "screenshot-narrow-text.png"));
        narrow.Host.Root.Input.DispatchClick(narrow.ByClass("at-tool-btn")[5]);
        narrow.PumpFrames();
        var sliders = narrow.ByClass("aw-slider");
        TestAssert.That(sliders.Count == 2 && sliders[0].BoundingRect.Bottom <= sliders[1].BoundingRect.Y &&
            sliders.All(s => s.BoundingRect.Width > 60 && s.BoundingRect.Bottom <= panel.Bottom),
            "Compact mosaic sliders should both be usable.");
        narrow.SaveScreenshot(Path.Combine(outDir, "screenshot-narrow-mosaic.png"));
        Echoes.TranslationProvider.SetCulture(System.Globalization.CultureInfo.CurrentUICulture);
        narrow.Unmount();
        regionView.DisposeView();
    }
    using (var tall = new AwaProbeHost(1024, 768))
    {
        var regionView = new RegionOverlayView(fullPng, monitor, annotateInline: true, []);
        tall.MountNode(regionView);
        regionView.EnterSelectionPixels(new PixelRect(10, 4, 400, 760));
        tall.PumpFrames();
        var panel = tall.One("at-stack").BoundingRect;
        TestAssert.That(panel.X == 418 && panel.Bottom <= 760, "Toolbar should sit beside a tall selection.");
        tall.Unmount();
        regionView.DisposeView();
    }
    Pass("Toolbar fits beside tall selections and above bottom-edge selections at 200% scale");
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
