using System.Drawing.Imaging;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using Echoes;
using XTools.Contracts;
using Screenshot;
using Screenshot.Capture;
using Screenshot.Views;
using Screenshot.Ocr;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingRectangle = System.Drawing.Rectangle;
using ParsedInput = Screenshot.Translation.ParsedInput;
using ScreenshotTranslationPool = Screenshot.Translation.TranslationPool;

CultureInfo.CurrentUICulture = new CultureInfo("zh-CN");
AppBuilder.Configure<Application>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
Application.Current!.Styles.Add(new FluentTheme());
using var shutdown = new CancellationTokenSource();
var checks = RunChecks(args.Contains("--download-models"));
_ = checks.ContinueWith(_ => shutdown.Cancel(), TaskScheduler.Default);
Avalonia.Threading.Dispatcher.UIThread.MainLoop(shutdown.Token);
await checks;

static async Task RunChecks(bool downloadModels)
{
    var tempRoot = Path.Combine(Path.GetTempPath(), "XTools-ScreenshotSettingsProbe-" + Guid.NewGuid().ToString("N"));
    var context = new Context { DataDirectory = tempRoot };
    var tempDir = Path.Combine(tempRoot, "shots");
    var intermediateDir = Path.Combine(tempRoot, "intermediate");
    var flushDir = Path.Combine(tempRoot, "flushed");
    var defaultDir = string.IsNullOrWhiteSpace(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))
        ? context.DataDirectory
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "XTools Screenshots");
    var initialProviderNames = new List<string>();
    var movedOrder = Array.Empty<string>();
    var movedProviderName = string.Empty;

    try
    {
        // Pass 0: fresh plugin. Opening settings must not write anything; each edit must save immediately.
        await using (var plugin = new ScreenshotPlugin())
        {
            await plugin.InitializeAsync(context, default);
            var settings = plugin.GetSettingsPage()!;
            var root = settings.Root;
            var window = new Window { Width = 880, Height = 520, Content = root };
            window.Show();
            window.UpdateLayout();

            var buttons = root.GetLogicalDescendants().OfType<Button>().ToList();
            if (buttons.Any(IsSaveButton))
                throw new InvalidOperationException("Settings page still contains a save button.");
            var pathBox = root.GetLogicalDescendants().OfType<TextBox>().Single(b => b.Name == "SaveDirectoryBox");
            var modelBox = root.GetLogicalDescendants().OfType<ComboBox>().Single(b => b.Name == "OcrModelBox");
            var targetBox = root.GetLogicalDescendants().OfType<ComboBox>().Single(b => b.Name == "TargetLanguageBox");
            var status = root.GetLogicalDescendants().OfType<TextBlock>().Single(b => b.Name == "SaveStatus");

            Check(context.Get("ocr.model") is null, "Opening settings wrote ocr.model.");
            Check(context.Get("translation.target") is null, "Opening settings wrote translation.target.");
            Check(context.Get("saveDirectory") is null, "Opening settings wrote saveDirectory.");
            Check(context.Get("translation.enabled") is null, "Opening settings wrote translation.enabled.");
            Check(modelBox.SelectedIndex == 0, $"Unexpected initial model index: {modelBox.SelectedIndex}");
            Check(targetBox.SelectedIndex == 0, $"Unexpected initial target index: {targetBox.SelectedIndex}");
            Check(pathBox.Text == defaultDir, $"Unexpected initial save folder: {pathBox.Text}");
            Check(status.Text == "更改会实时自动保存。", $"Unexpected initial status: {status.Text}");
            var checkboxes = root.GetLogicalDescendants().OfType<CheckBox>().ToList();
            Check(checkboxes.Count == 20 && checkboxes.All(cb => cb.IsChecked == true), "Initial providers should all be enabled.");

            // An uninstalled tier is never persisted just by selecting it.
            modelBox.SelectedIndex = 2;
            await CheckMissingModel(root, "Medium", "96");
            Check(context.Get("ocr.model") is null && modelBox.SelectedIndex == 0, "Cancel changed the OCR model.");
            Check(status.Text == "更改会实时自动保存。", "Cancel incorrectly reported that the model was saved.");

            // Default target language saves immediately.
            targetBox.SelectedIndex = 3;
            await Task.Delay(60);
            Check(context.Get("translation.target") == "en", $"Target language was not saved: {context.Get("translation.target")}");
            Check((status.Text ?? "").Contains("默认语言在下次打开翻译时生效"), $"Unexpected target status: {status.Text}");

            // Open the translation panel so we can verify it reacts to provider edits live.
            await using var panel = ((IUiCommandHandler)plugin.GetHandlers()["translate"])
                .CreateLayout(context, LauncherInput.FromText("翻译"))!;
            var providerBox = panel.Root.FindControl<ComboBox>("ProviderBox")!;
            initialProviderNames = providerBox.ItemsSource!.Cast<object>().Select(item => item.ToString()!).ToList();
            Check(initialProviderNames.Count == 20, $"Expected 20 providers, got {initialProviderNames.Count}");
            movedProviderName = initialProviderNames[1];

            // Move the second provider up: it must become first in both the settings page and the live panel.
            ClickButton(root, $"上移 {movedProviderName}");
            await Task.Delay(60);
            movedOrder = (context.Get("translation.enabled") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
            Check(movedOrder.Length == 20 && movedOrder[0] != movedOrder[1], $"Provider order was not persisted: {context.Get("translation.enabled")}");
            Check(providerBox.SelectedItem?.ToString() == movedProviderName, $"Panel did not switch to moved provider: {providerBox.SelectedItem}");
            Check(FirstCheckBox(root).Content?.ToString() == $"1.  {movedProviderName}", "Settings list did not reorder after move.");
            Check(status.Text == "已自动保存，已启用 20 个接口。", $"Unexpected provider status: {status.Text}");

            // Disable the first provider: the live panel must immediately drop it.
            FirstCheckBox(root).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(60);
            Check(context.Get("translation.enabled")!.Split(',', StringSplitOptions.RemoveEmptyEntries).Length == 19, "Disabling a provider was not saved.");
            Check(providerBox.ItemCount == 19, $"Panel did not drop disabled provider: {providerBox.ItemCount}");
            Check(providerBox.SelectedItem?.ToString() == initialProviderNames[0], $"Panel did not fall back to next provider: {providerBox.SelectedItem}");
            Check(status.Text == "已自动保存，已启用 19 个接口。", $"Unexpected disable status: {status.Text}");

            // Re-enable it: it must be appended to the end and saved.
            var reenable = root.GetLogicalDescendants().OfType<CheckBox>()
                .Single(cb => cb.Content?.ToString() == movedProviderName);
            reenable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(60);
            var reenabledOrder = context.Get("translation.enabled")!.Split(',', StringSplitOptions.RemoveEmptyEntries);
            Check(reenabledOrder.Length == 20 && reenabledOrder[^1] == movedOrder[0], $"Re-enabled provider was not appended: {context.Get("translation.enabled")}");
            Check(providerBox.ItemCount == 20, "Panel did not restore re-enabled provider.");

            // Folder path: debounce, then save.
            pathBox.Text = tempDir;
            await Task.Delay(150);
            Check(context.Get("saveDirectory") is null && !Directory.Exists(tempDir), "Folder was saved before the debounce elapsed.");
            await Task.Delay(550);
            Check(context.Get("saveDirectory") == Path.GetFullPath(tempDir), $"Folder was not saved: {context.Get("saveDirectory")}");
            Check(Directory.Exists(tempDir), "Saved folder was not created.");
            Check(status.Text == "已自动保存。", $"Unexpected folder status: {status.Text}");

            // Relative path: reject without overwriting the previous setting.
            pathBox.Text = "relative\\dir";
            await Task.Delay(700);
            Check(context.Get("saveDirectory") == Path.GetFullPath(tempDir), "Invalid relative path overwrote the saved folder.");
            Check(status.Text?.StartsWith("请输入完整的文件夹路径", StringComparison.Ordinal) == true, $"Unexpected invalid path status: {status.Text}");

            // Empty path restores the default folder and clears the stored override.
            pathBox.Text = "";
            await Task.Delay(700);
            Check(context.Get("saveDirectory") is null, $"Empty folder did not clear override: {context.Get("saveDirectory")}");
            Check(status.Text == "已自动保存。", $"Unexpected cleared folder status: {status.Text}");

            // Pending folder edit must be flushed when the settings page closes.
            pathBox.Text = flushDir;
            await settings.DisposeAsync();
            await settings.DisposeAsync();
            window.Close();
            Check(context.Get("saveDirectory") == Path.GetFullPath(flushDir), $"Pending folder edit was lost on close: {context.Get("saveDirectory")}");
            Check(Directory.Exists(flushDir), "Flushed folder was not created.");
        }

        // Simulate an upgrade with an old preference and a corrupted local model.
        context.Set("ocr.model", "medium");
        var badFile = OcrEngine.Models[2].Package!.CachePath(tempRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(badFile)!);
        File.WriteAllText(badFile, "truncated");
        await using (var plugin = new ScreenshotPlugin())
        {
            await plugin.InitializeAsync(context, default);
            var settings = plugin.GetSettingsPage()!;
            var root = settings.Root;
            var window = new Window { Width = 880, Height = 520, Content = root };
            window.Show();
            window.UpdateLayout();

            var pathBox = root.GetLogicalDescendants().OfType<TextBox>().Single(b => b.Name == "SaveDirectoryBox");
            var modelBox = root.GetLogicalDescendants().OfType<ComboBox>().Single(b => b.Name == "OcrModelBox");
            var targetBox = root.GetLogicalDescendants().OfType<ComboBox>().Single(b => b.Name == "TargetLanguageBox");
            var status = root.GetLogicalDescendants().OfType<TextBlock>().Single(b => b.Name == "SaveStatus");

            Check(modelBox.SelectedIndex == 0 && context.Get("ocr.model") == "medium", "Fallback lost the old preference.");
            var notice = root.FindControl<TextBlock>("ModelNotice")!;
            Check(notice.IsVisible && notice.Text!.Contains("Medium"), "Missing upgrade notice.");
            modelBox.SelectedIndex = 2;
            await CheckMissingModel(root, "Medium", "96");
            Check(context.Get("ocr.model") == "medium" && modelBox.SelectedIndex == 0, "Cancel overwrote the old preference.");
            Check(targetBox.SelectedIndex == 3, $"Target language was not restored: {targetBox.SelectedIndex}");
            Check(pathBox.Text == Path.GetFullPath(flushDir), $"Save folder was not restored: {pathBox.Text}");
            var restoredCheckBoxes = root.GetLogicalDescendants().OfType<CheckBox>().ToList();
            Check(restoredCheckBoxes.Count == 20 && restoredCheckBoxes.All(cb => cb.IsChecked == true), "Enabled providers were not restored.");
            Check(restoredCheckBoxes[0].Content?.ToString() == $"1.  {initialProviderNames[0]}", $"First provider was not restored: {restoredCheckBoxes[0].Content}");
            Check(restoredCheckBoxes[^1].Content?.ToString() == $"20.  {movedProviderName}", $"Re-enabled provider was not restored at the end: {restoredCheckBoxes[^1].Content}");

            await using var panel = ((IUiCommandHandler)plugin.GetHandlers()["translate"])
                .CreateLayout(context, LauncherInput.FromText("翻译"))!;
            var providerBox = panel.Root.FindControl<ComboBox>("ProviderBox")!;
            Check(providerBox.ItemCount == 20 && providerBox.SelectedItem?.ToString() == initialProviderNames[0], "Panel did not restore provider order.");

            // Select none: immediate save, live panel empties and disables.
            ClickButton(root, "全不选");
            await Task.Delay(60);
            Check(context.Get("translation.enabled") == "", $"Select none was not saved: {context.Get("translation.enabled")}");
            Check(providerBox.ItemCount == 0 && !providerBox.IsEnabled, "Panel did not clear disabled providers.");
            Check(root.GetLogicalDescendants().OfType<CheckBox>().All(cb => cb.IsChecked == false), "Not all checkboxes were cleared.");
            Check(status.Text == "已自动保存，所有翻译接口均已关闭。截图和文字识别仍可使用。", $"Unexpected select-none status: {status.Text}");

            // Select all: immediate save, live panel fills again.
            ClickButton(root, "全选");
            await Task.Delay(60);
            Check(context.Get("translation.enabled")!.Split(',', StringSplitOptions.RemoveEmptyEntries).Length == 20, "Select all was not saved.");
            Check(providerBox.ItemCount == 20 && providerBox.IsEnabled, "Panel did not restore all providers.");
            Check(status.Text == "已自动保存，已启用 20 个接口。", $"Unexpected select-all status: {status.Text}");

            await settings.DisposeAsync();
            window.Close();
        }

        // Explicit network smoke test. The default probe never downloads a model.
        if (downloadModels)
        {
            await using (var plugin = new ScreenshotPlugin())
            {
                await plugin.InitializeAsync(context, default);
                await using var settings = plugin.GetSettingsPage()!;
                var window = new Window { Width = 880, Height = 520, Content = settings.Root };
                window.Show();
                var picker = settings.Root.FindControl<ComboBox>("OcrModelBox")!;
                picker.SelectedIndex = 1;
                var dialog = await CheckMissingModel(settings.Root, "Small", "25", cancel: false);
                ClickNamed(dialog, "ConfirmDownload");
                Check(dialog.FindControl<Grid>("ProgressRow")!.IsVisible, "Progress not shown.");
                await WaitUntil(() => !dialog.IsVisible || dialog.FindControl<Button>("ConfirmDownload")!.IsVisible, 6000);
                Check(!dialog.IsVisible && picker.SelectedIndex == 1 && context.Get("ocr.model") == "small",
                    "Small was not downloaded and selected.");
                window.Close();
            }

            var offline = new FailedDownload();
            await using var restored = new OcrEngine(context, offline);
            await restored.RestoreAsync(default);
            Check(restored.CurrentModel.Id == "small", "Restart did not restore Small.");
            Check(await restored.TrySwitchAsync(OcrEngine.Models[0], false, null, default), "Tiny unavailable offline.");
            Check(await restored.TrySwitchAsync(OcrEngine.Models[1], false, null, default), "Cached Small unavailable offline.");
            Check(offline.Requests == 0, "Cache hit made an HTTP request.");
            Console.WriteLine("Confirmed Small download, restart and offline switching OK.");
        }

        // Pass 1.5: XAML-only shells construct, render, and keep their interaction state.
        {
            var toolbar = new AnnotationToolbar(showLongShot: true);
            var toolbarWindow = new Window { Width = 780, Height = 180, Content = toolbar };
            toolbarWindow.Show();
            toolbarWindow.UpdateLayout();
            var toolButtons = toolbar.GetLogicalDescendants().OfType<Button>().ToList();
            Check(toolButtons.Any(b => AutomationProperties.GetName(b) == "方框"), "Rectangle tool button was not created from XAML.");
            var ellipseButton = toolButtons.Single(b => AutomationProperties.GetName(b) == "圆圈");
            ellipseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(toolbar.CurrentTool.ToString() == "Ellipse", $"Toolbar did not switch tool: {toolbar.CurrentTool}");
            Check(toolButtons.Any(b => AutomationProperties.GetName(b) == "长截图" && b.IsVisible), "Long-shot button should be visible for the region overlay.");
            toolbarWindow.Close();

            var compactToolbar = new AnnotationToolbar(showLongShot: false);
            var compactWindow = new Window { Width = 780, Height = 180, Content = compactToolbar };
            compactWindow.Show();
            compactWindow.UpdateLayout();
            Check(compactToolbar.GetLogicalDescendants().OfType<Button>().All(b => AutomationProperties.GetName(b) != "长截图" || !b.IsVisible), "Long-shot button should be hidden for whole-image annotations.");
            compactWindow.Close();

            var inputWindow = new TextInputWindow();
            inputWindow.Show();
            inputWindow.UpdateLayout();
            Check(inputWindow.GetLogicalDescendants().OfType<TextBox>().Single().Name == "InputBox", "Text input window lost its XAML input.");
            inputWindow.Close();

            var indicator = new LongCaptureIndicator(new PixelPoint(0, 0), 320);
            indicator.Show();
            indicator.UpdateLayout();
            var status = indicator.GetLogicalDescendants().OfType<TextBlock>().Single(b => b.Name == "StatusText");
            Check((status.Text ?? string.Empty).Contains("320", StringComparison.Ordinal), $"Long-capture indicator status was not updated: {status.Text}");
            indicator.UpdateStatus(480, needsOverlap: true, reachedLimit: false);
            Check(!indicator.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "FinishButton").IsEnabled, "Finish should be disabled while stitching is paused.");
            indicator.Close();

            byte[] samplePng;
            using (var bitmap = new DrawingBitmap(96, 64))
            using (var pngStream = new MemoryStream())
            {
                bitmap.Save(pngStream, ImageFormat.Png);
                samplePng = pngStream.ToArray();
            }

            var annotationResult = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var annotation = new MaskAnnotationWindow(samplePng, showLongShot: false, result => annotationResult.TrySetResult(result));
            annotation.Show();
            annotation.UpdateLayout();
            Check(annotation.GetLogicalDescendants().OfType<AnnotationToolbar>().Count() == 1, "Whole-image annotation window did not load its XAML toolbar.");
            annotation.Close();
            Check(await annotationResult.Task is null, "Closing the annotation window should report cancellation.");

            var resultContext = new Context { DataDirectory = Path.Combine(tempRoot, "failed-download") };
            var handler = new FailedDownload();
            await using var resultEngine = new OcrEngine(resultContext, handler);
            using var translationPool = new ScreenshotTranslationPool(resultContext);
            var translationWindow = new TranslateResultWindow(
                resultContext,
                resultContext,
                translationPool,
                resultEngine,
                OcrSource.FromBytes(samplePng, "probe"),
                new ParsedInput(string.Empty, null, null));
            translationWindow.Show();
            translationWindow.UpdateLayout();
            Check(translationWindow.GetLogicalDescendants().OfType<TranslatePanelView>().Count() == 1, "Translation result window did not load its XAML-hosted panel.");
            var translate = translationWindow.GetLogicalDescendants().OfType<TranslatePanelView>().Single();
            var picker = translate.FindControl<ComboBox>("ModelBox")!;
            await WaitUntil(() => picker.IsEnabled);
            picker.SelectedIndex = 1;
            await CheckMissingModel(translate, "Small", "25");
            Check(picker.SelectedIndex == 0, "Cancel left the translation picker on Small.");
            translationWindow.Close();
            await Task.Delay(120);

            await using (var ocr = new OcrPanelLayout(resultContext, resultEngine, OcrSource.FromBytes(samplePng, "test")))
            {
                var ocrWindow = new Window { Width = 900, Height = 400, Content = ocr };
                ocrWindow.Show();
                await WaitUntil(() => ocr.FindControl<StackPanel>("ModelPickerPanel")!.IsEnabled);
                ClickNamed(ocr, "SmallModelButton");
                await CheckMissingModel(ocr, "Small", "25");
                Check(handler.Requests == 0, "Selection or cancel started a network request.");
                ClickNamed(ocr, "SmallModelButton");
                var dialog = await CheckMissingModel(ocr, "Small", "25", cancel: false);
                ClickNamed(dialog, "ConfirmDownload");
                await WaitUntil(() => handler.Requests == 1);
                Check(dialog.FindControl<Grid>("ProgressRow")!.IsVisible, "Missing download progress.");
                Check(dialog.FindControl<TextBlock>("PercentText")!.Text == "0%", "Missing percentage.");
                ClickNamed(dialog, "CancelDownload");
                await WaitUntil(() => !dialog.IsVisible);
                Check(resultContext.Get("ocr.model") is null, "Canceled download changed the preference.");
                ClickNamed(ocr, "SmallModelButton");
                await CheckMissingModel(ocr, "Small", "25", cancel: false);
                ClickNamed(dialog, "ConfirmDownload");
                await WaitUntil(() => handler.Requests == 2);
                handler.Release.TrySetResult();
                await WaitUntil(() => dialog.FindControl<Button>("ConfirmDownload")!.IsVisible);
                Check(dialog.FindControl<Button>("ConfirmDownload")!.Content?.ToString() == "重试", "Missing retry.");
                ClickNamed(dialog, "ConfirmDownload");
                await WaitUntil(() => handler.Requests == 3 && dialog.FindControl<Button>("ConfirmDownload")!.IsVisible);
                ClickNamed(dialog, "CancelDownload");
                Check(resultEngine.CurrentModel.Id == "tiny" && resultContext.Get("ocr.model") is null, "Failure changed the active model.");
                Check(!Directory.EnumerateFiles(tempRoot, "*.nupkg", SearchOption.AllDirectories).Any(), "Partial package leaked.");
                ocrWindow.Close();
            }

            var overlayResult = new TaskCompletionSource<OverlayResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var monitor = new MonitorInfo(new DrawingRectangle(0, 0, 1024, 768), new DrawingRectangle(0, 0, 1024, 728), 1);
            var overlay = new RegionOverlayWindow(samplePng, monitor, annotateInline: false, result => overlayResult.TrySetResult(result));
            overlay.Show();
            overlay.UpdateLayout();
            Check(overlay.GetLogicalDescendants().OfType<Canvas>().Any(c => c.Name == "OverlayCanvas"), "Region overlay did not load its XAML canvas.");
            overlay.Close();
            Check((await overlayResult.Task).Canceled, "Closing the region overlay should report cancellation.");
            CheckWindowSelection();

            var maskWindow = new LongCaptureMaskWindow();
            maskWindow.Show();
            maskWindow.UpdateLayout();
            Check(maskWindow.Frame is not null, "Long-capture mask window did not expose its XAML frame.");
            maskWindow.Close();

            var preview = new OcrPreview(new OcrPalette());
            var previewWindow = new Window { Width = 420, Height = 240, Content = preview.Root };
            previewWindow.Show();
            previewWindow.UpdateLayout();
            preview.Dispose();
            previewWindow.Close();
        }

        // Pass 2: shared Echoes culture switch updates static XAML copy and fresh dynamic copy.
        var originalCulture = CultureInfo.CurrentUICulture;
        var originalEchoesCulture = TranslationProvider.Culture;
        var english = CultureInfo.GetCultureInfo("en-US");
        try
        {
            CultureInfo.CurrentUICulture = english;
            TranslationProvider.SetCulture(english);
            await Task.Delay(60);

            await using (var plugin = new ScreenshotPlugin())
            {
                await plugin.InitializeAsync(new Context(), default);
                var settings = plugin.GetSettingsPage()!;
                var root = settings.Root;
                var window = new Window { Width = 880, Height = 520, Content = root };
                window.Show();
                window.UpdateLayout();
                var status = root.GetLogicalDescendants().OfType<TextBlock>().Single(b => b.Name == "SaveStatus");
                Check(status.Text == "Changes are saved automatically.", $"English initial status was not localized: {status.Text}");
                Check(HasText(root, "Screenshot save folder") && HasText(root, "Translation providers"), "English static XAML copy was not applied.");
                ClickButton(root, "Select all");
                await Task.Delay(60);
                Check((status.Text ?? string.Empty).StartsWith("Auto-saved", StringComparison.Ordinal), $"English bound action did not use localized automation text: {status.Text}");
                await settings.DisposeAsync();
                window.Close();

                await using var panel = ((IUiCommandHandler)plugin.GetHandlers()["translate"])
                    .CreateLayout(new Context(), LauncherInput.FromText("翻译 hello"))!;
                var title = panel.Root.FindControl<TextBlock>("TitleText");
                Check(title?.Text == "Translate", $"Fresh translation panel did not use English: {title?.Text}");
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
            TranslationProvider.SetCulture(originalEchoesCulture);
        }

        Console.WriteLine("Screenshot settings probe OK.");
    }
    finally
    {
        if (Directory.Exists(tempRoot))
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task WaitUntil(Func<bool> condition, int attempts = 500)
    {
        for (int i = 0; i < attempts && !condition(); i++) await Task.Delay(20);
        Check(condition(), "Timed out waiting for UI state.");
    }

    static void ClickNamed(Control root, string name) =>
        root.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static async Task<OcrModelDialog> CheckMissingModel(Control root, string tier, string size, bool cancel = true)
    {
        var dialog = root.FindControl<OcrModelDialog>("ModelDialog")!;
        await WaitUntil(() => dialog.IsVisible && dialog.FindControl<Button>("ConfirmDownload")!.IsVisible);
        var message = dialog.FindControl<TextBlock>("DialogMessage")!.Text!;
        Check(message.Contains(tier) && message.Contains("NuGet") && message.Contains(size), $"Bad prompt: {message}");
        if (cancel)
        {
            ClickNamed(dialog, "CancelDownload");
            Check(!dialog.IsVisible, "Cancel did not dismiss the dialog.");
        }
        return dialog;
    }

    static void CheckWindowSelection()
    {
        // Exercise the Win32 bindings without requiring a particular application to be open.
        var desktop = ScreenGeometry.VirtualScreenBounds();
        foreach (var window in WindowTarget.Snapshot(desktop))
            Check(window.Handle != 0 && window.Frame.Contains(window.Client), "Invalid native window geometry.");

        var bounds = new DrawingRectangle(-1200, -90, 1200, 900);
        var monitor = new MonitorInfo(bounds, bounds, 1.5);
        var front = WindowTarget.Create(1, new(-1050, 60, 600, 450), new(-1044, 105, 588, 399), bounds)!;
        var back = WindowTarget.Create(2, new(-1300, -120, 1100, 840), DrawingRectangle.Empty, bounds)!;
        Check(back.Frame == new PixelRect(0, 0, 1000, 810) && back.Client == back.Frame, "Window clipping or fallback failed.");
        Check(WindowTarget.Create(3, new(0, 0, 100, 100), default, bounds) is null, "Off-monitor window was included.");

        using var bitmap = new DrawingBitmap(bounds.Width, bounds.Height);
        var png = ImageCodec.EncodePng(bitmap);
        OverlayResult? result = null;
        RegionOverlayWindow Open(bool annotate, bool selectWindows = true)
        {
            result = null;
            var overlay = new RegionOverlayWindow(png, monitor, annotate, r => result = r, selectWindows ? [front, back] : null);
            overlay.Show();
            overlay.UpdateLayout();
            return overlay;
        }

        var point = new Point(150, 150);
        var shot = Open(true);
        var border = shot.FindControl<Border>("SelectionBorder")!;
        shot.MouseMove(point);
        Check(border.Width == 400 && Canvas.GetTop(border) == 100, $"Wrong window or scale: {border.Width}, {Canvas.GetTop(border)}.");
        Check(shot.FindControl<TextBlock>("SizeText")!.Text == "600 × 450", "Hover did not report physical pixels.");
        shot.MouseMove(new Point(50, 50));
        Check(Canvas.GetTop(border) == 0, "Hover did not switch to the underlying window.");
        shot.MouseMove(new Point(750, 550));
        Check(border.Width == 0, "Leaving all windows did not clear the preview.");
        shot.MouseDown(point, MouseButton.Left);
        shot.MouseUp(new Point(152, 151), MouseButton.Left);
        var view = shot.GetLogicalDescendants().OfType<AnnotationView>().Single();
        Check(view.ImageWidth == 600 && view.ImageHeight == 450, "Click did not annotate the visible frame.");
        ClickButton(shot, "长截图");
        Check(result is { StartLongShot: true } && result.Region == front.Client, "Inline long shot lost the client area.");

        var scrolling = Open(false);
        scrolling.MouseMove(point);
        Check(Canvas.GetTop(scrolling.FindControl<Border>("SelectionBorder")!) == 130, "Long-shot preview includes the title bar.");
        scrolling.MouseDown(point, MouseButton.Left);
        scrolling.MouseUp(point, MouseButton.Left);
        Check(result?.Region == new PixelRect(156, 195, 588, 399), "Long-shot click lost client pixels.");

        var drag = Open(false);
        drag.MouseDown(point, MouseButton.Left);
        drag.MouseMove(new Point(300, 150));
        drag.MouseUp(point, MouseButton.Left);
        Check(result is null, "Dragging back to the start incorrectly selected a window.");
        drag.MouseDown(point, MouseButton.Left);
        drag.MouseMove(new Point(50, 70));
        drag.MouseUp(new Point(50, 70), MouseButton.Left);
        Check(result?.Region == new PixelRect(75, 105, 150, 120), $"Manual drag selected {result?.Region}.");

        var region = Open(true);
        region.MouseDown(point, MouseButton.Left);
        region.MouseMove(new Point(350, 250));
        region.MouseUp(new Point(350, 250), MouseButton.Left);
        var drawn = region.GetLogicalDescendants().OfType<AnnotationView>().Single();
        Check(drawn.ImageWidth == 300 && drawn.ImageHeight == 150, "Region drag snapped to a window.");
        ClickButton(region, "长截图");
        Check(result?.Region == new PixelRect(225, 225, 300, 150), "Long shot did not retain the manually drawn region.");

        var manual = Open(false, selectWindows: false);
        manual.MouseDown(point, MouseButton.Left);
        manual.MouseUp(point, MouseButton.Left);
        Check(result is null, "Drag-only capture responded to a click.");
        manual.MouseDown(point, MouseButton.Right);
        Check(result is { Canceled: true }, "Right-click did not cancel selection.");
    }

    static bool IsSaveButton(Button button)
    {
        var texts = new[]
        {
            AutomationProperties.GetName(button),
            ToolTip.GetTip(button)?.ToString(),
            button.Content?.ToString(),
        };
        return texts.Any(text => text is "保存设置" or "Save settings" or "保存" or "Save");
    }

    static bool HasText(Control root, string expected) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.Text == expected);

    static CheckBox FirstCheckBox(Control root) => root.GetLogicalDescendants().OfType<CheckBox>().First();

    static void ClickButton(Control root, string label)
    {
        var button = root.GetLogicalDescendants().OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b) == label && b.IsEnabled)
            ?? throw new InvalidOperationException($"Enabled button not found: {label}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

sealed class Context : IPluginContext, IPluginStorage, ILayoutContext, IUiDispatcher, IPluginLogger
{
    readonly Dictionary<string, string> data = new();
    public string PluginId => "screenshot";
    public string PluginDirectory => AppContext.BaseDirectory;
    public string DataDirectory { get; init; } = Path.GetTempPath();
    public Version HostVersion => new(1, 0);
    public IPluginStorage Storage => this;
    public IPluginLogger Log => this;
    public IPluginContext Plugin => this;
    public string CommandId => "translate";
    public CancellationToken CancellationToken => default;
    public IUiDispatcher Dispatcher => this;
    public bool CheckAccess() => true;
    public void Post(Action action) => Avalonia.Threading.Dispatcher.UIThread.Post(action);
    public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    public void Close(CommandAction action) { }
    public string? Get(string key) => data.GetValueOrDefault(key);
    public bool Remove(string key) => data.Remove(key);
    public void Set(string key, string? value)
    {
        if (value is null) Remove(key);
        else data[key] = value;
    }
    public IReadOnlyDictionary<string, string> GetAll() => data;
    public void Debug(string message) { }
    public void Info(string message) { }
    public void Warn(string message) => Console.WriteLine(message);
    public void Error(string message, Exception? exception = null) => throw new Exception(message, exception);
}

sealed class FailedDownload : HttpMessageHandler
{
    public int Requests;
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Interlocked.Increment(ref Requests);
        await Release.Task.WaitAsync(token);
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("invalid package") };
    }
}
