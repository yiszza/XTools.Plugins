using Screenshot.Localization;
using System.Globalization;
using XTools.Contracts;
using Screenshot.Ocr;
using Screenshot.Services;
using Screenshot.Translation;
using Screenshot.Views;

namespace Screenshot;

/// <summary>
/// 截图工具插件入口：截图、全屏截图、长截图、最近截图，以及合并进来的文字识别（纯文字识别与截图并识别）
/// 和文本翻译（文本/图片翻译与截图并翻译）。
/// Entry point of the screenshot plugin: capture, fullscreen capture, long capture, recent shots, plus the merged
/// OCR commands (recognize existing images and capture-and-recognize) and translation commands (text/image
/// translation and capture-and-translate).
/// </summary>
public sealed class ScreenshotPlugin : IPlugin
{
    private OcrEngine? _ocrEngine;
    private TranslationPool? _translations;
    private ScreenshotService? _service;

    /// <inheritdoc />
    public async Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        // OCR 引擎只创建实例，模型在首次识别时才加载，不拖慢宿主启动；恢复上次选择的模型档位（默认 tiny）。
        // The OCR engine is only constructed here; the model loads on first recognition so host startup stays fast,
        // and the previously selected tier is restored (tiny by default).
        _ocrEngine = new OcrEngine(context);
        await _ocrEngine.RestoreAsync(cancellationToken);
        var model = _ocrEngine.CurrentModel;
        _translations = new TranslationPool(context.Storage);
        _service = new ScreenshotService(context, _ocrEngine, _translations);
        context.Log.Info($"截图工具已初始化，保存目录为 {_service.SaveDirectory}，文字识别模型 {model.Name}（{model.Summary}，模型在首次识别时加载），翻译线路 {_translations.ProviderCount} 条。");
    }

    public ILayout? GetSettingsPage() =>
        _service is not null && _translations is not null && _ocrEngine is not null
            ? new ScreenshotSettingsLayout(_service, _translations, _ocrEngine) : null;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        var service = _service ?? throw new InvalidOperationException(Strings.plugin_plugin_not_initialized.CurrentValue);
        var engine = _ocrEngine ?? throw new InvalidOperationException(Strings.plugin_plugin_not_initialized.CurrentValue);
        var translations = _translations ?? throw new InvalidOperationException(Strings.plugin_plugin_not_initialized.CurrentValue);
        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["capture"] = new CaptureActionHandler(service, ShotMode.Region),
            ["quick"] = new CaptureActionHandler(service, ShotMode.FullScreen),
            ["long"] = new CaptureActionHandler(service, ShotMode.Long),
            ["recent"] = new RecentShotsHandler(service),
            ["recognize"] = new RecognizeHandler(engine),
            ["capture-ocr"] = new CaptureOcrActionHandler(service),
            ["translate"] = new TranslateCommandHandler(translations, engine),
            ["capture-translate"] = new CaptureTranslateActionHandler(service),
        };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var service = _service;
        var engine = _ocrEngine;
        var translations = _translations;
        _service = null;
        _ocrEngine = null;
        _translations = null;
        if (service is not null)
        {
            // 先关闭截图与识别窗口（会取消进行中的识别和翻译），再释放 OCR 模型与翻译池。
            // Close capture, OCR and translation windows first (cancelling in-flight recognition and translation),
            // then release the OCR model and translation pool.
            await service.DisposeAsync().ConfigureAwait(false);
        }

        if (engine is not null)
        {
            await engine.DisposeAsync().ConfigureAwait(false);
        }

        translations?.Dispose();
    }
}

/// <summary>
/// 从启动器或快捷键执行截图。
/// Capture from the launcher or directly via a hotkey.
/// </summary>
internal sealed class CaptureActionHandler : ICommandHandler, IActionCommandHandler
{
    private readonly ScreenshotService _service;
    private readonly ShotMode _mode;

    public bool PreserveLauncherOnHotkey => true;

    public async Task<CommandAction> ExecuteHotkeyAsync(CommandContext context, LauncherInput input)
    {
        await _service.StartCaptureAsync(_mode, context.Dispatcher, waitForHide: false).ConfigureAwait(false);
        return new CommandAction.KeepOpen(null);
    }

    public CaptureActionHandler(ScreenshotService service, ShotMode mode)
    {
        _service = service;
        _mode = mode;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        // 宿主要等处理器返回后才隐藏窗口，抓屏放在后台任务里，等隐藏生效再拍。
        // The host hides the window only after the handler returns, so the capture runs in the background and waits for the hide.
        _ = _service.StartCaptureAsync(_mode, context.Dispatcher, waitForHide: true);
        return Task.FromResult<CommandAction>(new CommandAction.Hide());
    }
}

/// <summary>
/// “文字识别”界面命令（纯文字识别）：接受图片输入或剪贴板图片，把图片交给 OCR 引擎，在面板里展示结果。
/// The "recognize" UI command (plain OCR): takes an image input or the clipboard image, runs the OCR engine,
/// and shows the result in the panel.
/// </summary>
internal sealed class RecognizeHandler : ICommandHandler, IUiCommandHandler
{
    private readonly OcrEngine _engine;

    public RecognizeHandler(OcrEngine engine)
    {
        _engine = engine;
    }

    public ILayout? CreateLayout(ILayoutContext context, LauncherInput input) =>
        new OcrPanelLayout(context, _engine, OcrSource.FromInput(input));
}

/// <summary>
/// “截图并识别”动作命令：由宿主隐藏启动器后，在后台抓屏并框选区域，裁剪后把选区交给识别结果窗口。
/// The "capture-ocr" action command: after the host hides the launcher, grabs the screen in the background,
/// selects a region, crops it, and hands it to the OCR result window.
/// </summary>
internal sealed class CaptureOcrActionHandler : ICommandHandler, IActionCommandHandler
{
    private readonly ScreenshotService _service;

    public CaptureOcrActionHandler(ScreenshotService service)
    {
        _service = service;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        // 与区域截图一致：宿主要等处理器返回后才隐藏窗口，抓屏与框选放到后台任务里，等隐藏生效再拍。
        // Same as region capture: the host hides the window only after the handler returns, so the capture runs in
        // the background and waits for the hide.
        _service.StartCaptureOcr(context.Dispatcher);
        return Task.FromResult<CommandAction>(new CommandAction.Hide());
    }
}

/// <summary>
/// “翻译”界面命令：文本输入直接翻译；图片 / 图片文件输入先本地 OCR 提取文字，再翻译识别结果。
/// The "translate" UI command: text input is translated directly; image or image-file input runs local OCR first,
/// then translates the recognized text.
/// </summary>
internal sealed class TranslateCommandHandler : IUiCommandHandler, IInputMatcher
{
    public bool CanMatch(LauncherInput input) =>
        input.Items.Count > 0 || !string.IsNullOrWhiteSpace(input.Text);

    private readonly TranslationPool _pool;
    private readonly OcrEngine _engine;

    public TranslateCommandHandler(TranslationPool pool, OcrEngine engine)
    {
        _pool = pool;
        _engine = engine;
    }

    public ILayout? CreateLayout(ILayoutContext context, LauncherInput input)
    {
        var image = OcrSource.FromInput(input);
        var parsed = InputTextParser.Parse(input.Text);
        // 图片输入时正文来自 OCR，文本只保留“中译英”等方向暗示；文本输入时正文与暗示都来自命令文本。
        // For image input the body comes from OCR and the text only carries direction hints; for text input both
        // the body and hints come from the command text.
        var text = image is null ? parsed.Text : string.Empty;
        return new TranslatePanelLayout(
            context,
            _pool,
            _engine,
            new ParsedInput(text, parsed.SourceHint, parsed.TargetHint),
            image);
    }
}

/// <summary>
/// “截图并翻译”动作命令：由宿主隐藏启动器后，在后台抓屏并框选区域，裁剪后先 OCR 再翻译，最后在翻译结果窗口展示。
/// The "capture-translate" action command: after the host hides the launcher, grabs the screen in the background,
/// selects a region, crops it, runs OCR and translation, and shows the result in the translation window.
/// </summary>
internal sealed class CaptureTranslateActionHandler : ICommandHandler, IActionCommandHandler
{
    private readonly ScreenshotService _service;

    public CaptureTranslateActionHandler(ScreenshotService service)
    {
        _service = service;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        // 与区域截图、截图并识别一致：宿主要等处理器返回后才隐藏窗口，抓屏与框选放到后台任务里，等隐藏生效再拍。
        _service.StartCaptureTranslate(context.Dispatcher, InputTextParser.Parse(input.Text));
        return Task.FromResult<CommandAction>(new CommandAction.Hide());
    }
}

/// <summary>
/// “最近截图”结果命令：列出保存目录中的截图，可直接打开或定位文件。
/// The "recent screenshots" results command: lists screenshots in the save directory and opens or reveals them.
/// </summary>
internal sealed class RecentShotsHandler : ICommandHandler, IResultsCommandHandler
{
    private const int MaximumShots = 10;
    private const string FolderItemId = "folder";

    private readonly ScreenshotService _service;

    public RecentShotsHandler(ScreenshotService service)
    {
        _service = service;
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var shots = _service.GetRecentShots(MaximumShots);
        if (shots.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CommandResultItem>>(
            [
                new CommandResultItem
                {
                    Id = "empty",
                    Title = Strings.plugin_no_screenshots_yet.CurrentValue,
                    Subtitle = Strings.plugin_use_screenshot_scrolling_screenshot_command_start.CurrentValue,
                    Icon = IconSpec.FromEmoji("🖼"),
                },
            ]);
        }

        var items = new List<CommandResultItem>(shots.Count + 1)
        {
            new()
            {
                Id = FolderItemId,
                Title = Strings.plugin_open_screenshots_folder.CurrentValue,
                Subtitle = _service.SaveDirectory,
                Icon = IconSpec.FromEmoji("📁"),
            },
        };

        foreach (var shot in shots)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            items.Add(new CommandResultItem
            {
                Id = shot.Path,
                Title = Path.GetFileName(shot.Path),
                Subtitle = string.Format(Strings.plugin_open.CurrentValue, shot.LastWriteTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)),
                Icon = IconSpec.FromFile(shot.Path),
            });
        }

        return Task.FromResult<IReadOnlyList<CommandResultItem>>(items);
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        if (itemId == FolderItemId)
        {
            return Task.FromResult<CommandAction>(new CommandAction.OpenPath(_service.SaveDirectory));
        }

        if (itemId == "empty")
        {
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(null));
        }

        return Task.FromResult<CommandAction>(File.Exists(itemId)
            ? new CommandAction.OpenPath(itemId)
            : new CommandAction.KeepOpen(Strings.plugin_screenshot_file_no_longer_exists.CurrentValue));
    }
}
