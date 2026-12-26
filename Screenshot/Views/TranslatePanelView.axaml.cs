using Screenshot.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using XTools.Contracts;
using Screenshot.Ocr;
using Screenshot.Translation;

namespace Screenshot.Views;

/// <summary>
/// 翻译面板视图：搜索框实时驱动输入，支持多行编辑、语言切换、手动选择接口与复制/粘贴；
/// 图片或截图输入时先在本面板内完成本地 OCR（与“文字识别”共用模型档位），识别出的文字回填到原文框后自动翻译。
/// Translation panel view: the launcher search box drives live input, with multi-line editing, language
/// switching, manual provider selection and copy/paste actions. For image or screenshot input it first runs local OCR
/// in the panel (sharing the model tier with the OCR commands), fills the recognized text into the source box,
/// and translates it automatically.
/// </summary>
public sealed partial class TranslatePanelView : UserControl
{
    private const int SearchDebounceMs = 320;
    private const int EditDebounceMs = 380;

    private ILayoutContext? _context;
    private TranslationPool? _pool;
    private OcrEngine? _engine;
    private IPluginLogger? _log;
    private CancellationTokenSource? _workCts;
    private CancellationTokenSource? _ocrCts;
    private int _ocrGeneration;
    private bool _disposed;
    private bool _settingInput;
    private bool _settingModel;
    private bool _searchHadText;
    private bool _hasResult;
    private bool _ocrStatusIsError;
    private string _resultText = string.Empty;
    private string _ocrStatus = string.Empty;
    private string _detectedDirection = string.Empty;
    private OcrSource? _imageSource;
    private Bitmap? _bitmap;
    private bool _previewFailed;

    public TranslatePanelView()
    {
        InitializeComponent();
    }

    // The launcher measures with unlimited height. Reserve the editor space even for empty text.
    protected override Size MeasureOverride(Size availableSize)
    {
        var measured = base.MeasureOverride(availableSize);
        return double.IsFinite(availableSize.Height)
            ? new Size(measured.Width, availableSize.Height)
            : measured;
    }

    internal void Initialize(
        ILayoutContext context,
        TranslationPool pool,
        OcrEngine engine,
        ParsedInput input,
        OcrSource? image,
        bool standalone)
    {
        _context = context;
        _pool = pool;
        _engine = engine;
        _log = context.Plugin.Log;
        _imageSource = image;

        if (standalone)
        {
            TitleText.Text = Strings.view_translate_panel_view_axaml_capture_translate.CurrentValue;
        }
        RefreshProviders();
        pool.ProvidersChanged += RefreshProviders;
        ProviderBox.SelectionChanged += OnLanguageChanged;

        var sourceLabels = LanguageCatalog.SourceOptions.Select(static option => option.Label).ToList();
        var targetLabels = LanguageCatalog.TargetOptions.Select(static option => option.Label).ToList();

        _settingInput = true;
        SourceBox.ItemsSource = sourceLabels;
        TargetBox.ItemsSource = targetLabels;
        SourceBox.SelectedIndex = 0;
        TargetBox.SelectedIndex = 0;

        if (input.SourceHint is { } sourceHint)
        {
            var normalizedHint = LanguageCatalog.Normalize(sourceHint);
            for (var i = 0; i < LanguageCatalog.SourceOptions.Count; i++)
            {
                if (LanguageCatalog.SourceOptions[i].Code == normalizedHint)
                {
                    SourceBox.SelectedIndex = i;
                    break;
                }
            }
        }

        if ((input.TargetHint ?? context.Plugin.Storage.Get("translation.target")) is { } targetHint)
        {
            var normalized = LanguageCatalog.Normalize(targetHint);
            var index = -1;
            for (var i = 0; i < LanguageCatalog.TargetOptions.Count; i++)
            {
                if (LanguageCatalog.TargetOptions[i].Code == normalized)
                {
                    index = i;
                    break;
                }
            }

            if (index >= 0)
            {
                TargetBox.SelectedIndex = index;
            }
        }

        _settingInput = false;

        InputBox.TextChanged += OnInputTextChanged;
        InputBox.KeyDown += OnInputKeyDown;
        SourceBox.SelectionChanged += OnLanguageChanged;
        TargetBox.SelectionChanged += OnLanguageChanged;
        CopyButton.Click += OnCopyClick;
        PasteButton.Click += OnPasteClick;
        RetryButton.Click += OnRetryClick;
        CloseButton.Click += OnCloseClick;

        if (image is not null)
        {
            ImagePanel.IsVisible = true;
            ModelBox.ItemsSource = OcrEngine.Models.Select(static model => model.Summary).ToList();
            ModelDialog.Attach(engine, PanelContent, ModelNotice, RefreshModel, StartOcr);
            ModelBox.SelectionChanged += OnModelChanged;
            ShowPreview(image);
            UpdateCharCount();
            StartOcr();
            return;
        }

        ImagePanel.IsVisible = false;
        InputBox.IsEnabled = true;
        InputBox.PlaceholderText = Strings.view_translate_panel_view_axaml_type_paste_text_translate.CurrentValue;
        if (!string.IsNullOrWhiteSpace(input.Text))
        {
            SetInputText(input.Text);
            ScheduleTranslate(0);
        }
        else
        {
            UpdateCharCount();
            ShowIdle();
        }
    }

    /// <summary>宿主转发搜索框文本；进入布局时的首次空文本回调不会清掉命令里携带的正文。</summary>
    internal void HandleSearchText(string text)
    {
        if (_disposed || _imageSource is not null)
        {
            return;
        }

        text ??= string.Empty;
        if (text.Length == 0)
        {
            if (_searchHadText)
            {
                _searchHadText = false;
                CancelWork();
                SetInputText(string.Empty);
                ShowIdle();
            }

            return;
        }

        _searchHadText = true;
        if (string.Equals(text, InputBox.Text ?? string.Empty, StringComparison.Ordinal))
        {
            // 已是当前正文（宿主回显或重复通知）：不打断正在进行的翻译。
            return;
        }

        SetInputText(text);
        ScheduleTranslate(SearchDebounceMs);
    }

    /// <summary>
    /// 独立结果窗口在剪贴板写入失败或没有可复制内容时调用，在面板内提示并保留当前译文。
    /// Called by the standalone result window when clipboard writing fails or there is nothing to copy; shows the
    /// warning inside the panel and keeps the current translation.
    /// </summary>
    internal void ShowActionWarning(string message)
    {
        if (_disposed)
        {
            return;
        }

        StatusText.Classes.Set("error", true);
        StatusText.Text = message;
    }

    internal void Detach()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ModelDialog.Dispose();
        _ocrGeneration++;
        InputBox.TextChanged -= OnInputTextChanged;
        InputBox.KeyDown -= OnInputKeyDown;
        SourceBox.SelectionChanged -= OnLanguageChanged;
        TargetBox.SelectionChanged -= OnLanguageChanged;
        ModelBox.SelectionChanged -= OnModelChanged;
        CopyButton.Click -= OnCopyClick;
        PasteButton.Click -= OnPasteClick;
        RetryButton.Click -= OnRetryClick;
        CloseButton.Click -= OnCloseClick;

        CancelWork();
        CancelOcr();

        _bitmap?.Dispose();
        _bitmap = null;
        ImagePreview.Source = null;
        _imageSource = null;
        _context = null;
        ProviderBox.SelectionChanged -= OnLanguageChanged;
        if (_pool is not null) _pool.ProvidersChanged -= RefreshProviders;
        ProviderBox.ItemsSource = null;
        _pool = null;
        _engine = null;
        _log = null;
    }

    private void RefreshProviders()
    {
        if (_disposed || _pool is null) return;

        var previous = ProviderBox.SelectedItem as TranslationProvider;
        var providers = _pool.EnabledProviders;
        _settingInput = true;
        ProviderBox.ItemsSource = providers;
        ProviderBox.SelectedItem = providers.FirstOrDefault();
        ProviderBox.IsEnabled = providers.Count > 0;
        _settingInput = false;

        if (previous == ProviderBox.SelectedItem) return;
        if (string.IsNullOrWhiteSpace(InputBox.Text))
        {
            if (_imageSource is null) ShowIdle();
            return;
        }
        CancelWork();
        ShowIdle();
        RetryButton.IsEnabled = providers.Count > 0;
        if (providers.Count > 0) StatusText.Text = Strings.view_translate_panel_view_axaml_providers_updated_click_retry_translate_new.CurrentValue;
    }

    private void RefreshModel()
    {
        if (_engine is not { } engine) return;
        _settingModel = true;
        try
        {
            var model = engine.CurrentModel;
            ModelBox.SelectedIndex = OcrEngine.Models.ToList().IndexOf(model);
            ToolTip.SetTip(ModelBox, string.Format(Strings.view_translate_panel_view_axaml_ocr_model.CurrentValue, model.Summary, model.Name));
        }
        finally { _settingModel = false; }
    }

    private void OnModelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_disposed || _settingModel || _engine is null || _context is null)
        {
            return;
        }

        var index = ModelBox.SelectedIndex;
        if (index < 0 || index >= OcrEngine.Models.Count)
        {
            return;
        }

        ModelDialog.Request(OcrEngine.Models[index]);
    }

    private void ShowPreview(OcrSource source)
    {
        ImageNameText.Text = source.DisplayName;
        ToolTip.SetTip(ImageNameText, source.DisplayName);
        try
        {
            using var stream = new MemoryStream(source.ReadAllBytes(), writable: false);
            _bitmap = new Bitmap(stream);
            ImagePreview.Source = _bitmap;
            ImageSizeText.Text = $"{_bitmap.PixelSize.Width} × {_bitmap.PixelSize.Height} px";
            _previewFailed = false;
            ImageOverlayText.IsVisible = false;
        }
        catch (Exception ex)
        {
            _log?.Warn($"图片预览失败：{ex.Message}");
            ImagePreview.Source = null;
            ImageSizeText.Text = string.Empty;
            _previewFailed = true;
            ImageOverlayText.Text = Strings.view_translate_panel_view_axaml_could_not_preview_image.CurrentValue;
            ImageOverlayText.IsVisible = true;
        }
    }

    private void SetInputText(string text)
    {
        if (string.Equals(InputBox.Text ?? string.Empty, text, StringComparison.Ordinal))
        {
            UpdateCharCount();
            return;
        }

        _settingInput = true;
        try
        {
            InputBox.Text = text;
        }
        finally
        {
            _settingInput = false;
        }

        UpdateCharCount();
    }

    private void UpdateCharCount()
    {
        var length = (InputBox.Text ?? string.Empty).Trim().Length;
        CharCountText.Text = $"{length} / {TranslationPool.MaxInputLength}";
        CharCountText.Classes.Set("error", length > TranslationPool.MaxInputLength);
    }

    private void UpdateDirection()
    {
        if (_imageSource is null)
        {
            DirectionText.Classes.Set("error", false);
            DirectionText.Text = _detectedDirection;
            return;
        }

        DirectionText.Classes.Set("error", _ocrStatusIsError);
        DirectionText.Text = string.IsNullOrEmpty(_detectedDirection)
            ? _ocrStatus
            : $"{_ocrStatus} · {_detectedDirection}";
    }

    private void OnInputTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_disposed || _settingInput)
        {
            return;
        }

        UpdateCharCount();
        var text = InputBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            CancelWork();
            ShowIdle();
            return;
        }

        ScheduleTranslate(EditDebounceMs);
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            e.Handled = true;
            if (!string.IsNullOrWhiteSpace(InputBox.Text))
            {
                ScheduleTranslate(0);
            }
        }
    }

    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_disposed || _settingInput)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(InputBox.Text))
        {
            ScheduleTranslate(0);
        }
    }

    private void StartOcr()
    {
        var context = _context;
        var engine = _engine;
        var source = _imageSource;
        if (_disposed || context is null || engine is null || source is null)
        {
            return;
        }

        CancelWork();
        CancelOcr();
        var generation = ++_ocrGeneration;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        _ocrCts = cts;
        _ocrStatus = Strings.view_translate_panel_view_axaml_recognizing_image.CurrentValue;
        _ocrStatusIsError = false;
        _detectedDirection = string.Empty;
        UpdateDirection();

        // 预览失败时保留“无法预览这张图片”提示，避免被识别状态覆盖。
        // Keep the preview failure notice visible instead of clearing it when OCR starts.
        ImageOverlayText.IsVisible = _previewFailed;
        OcrProgress.IsVisible = true;
        OcrProgress.IsIndeterminate = true;
        ModelBox.IsEnabled = false;
        InputBox.IsEnabled = false;
        InputBox.PlaceholderText = Strings.view_translate_panel_view_axaml_recognizing_text_image.CurrentValue;
        SetInputText(string.Empty);
        ShowIdle();
        StatusText.Text = Strings.view_translate_panel_view_axaml_recognizing_text_image.CurrentValue;
        ResultPlaceholder.Text = Strings.view_translate_panel_view_axaml_translates_automatically_after_recognition.CurrentValue;
        _ = RunOcrAsync(source, engine, cts, generation);
    }

    private async Task RunOcrAsync(
        OcrSource source,
        OcrEngine engine,
        CancellationTokenSource cts,
        int generation)
    {
        var token = cts.Token;
        try
        {
            var document = await Task.Run(
                () =>
                {
                    using var bitmap = ImageDecoder.Load(source);
                    var image = ImageDecoder.ToBgra32(bitmap);
                    return engine.Recognize(image, token);
                },
                token).ConfigureAwait(false);

            if (!token.IsCancellationRequested)
            {
                Post(() =>
                {
                    if (_ocrGeneration == generation && !token.IsCancellationRequested)
                    {
                        ApplyOcrDocument(document);
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // 切换模型、重试或布局关闭时取消旧识别。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Error("图片文字识别失败。", ex);
            if (!token.IsCancellationRequested)
            {
                Post(() =>
                {
                    if (_ocrGeneration == generation && !token.IsCancellationRequested)
                    {
                        ApplyOcrError(ex);
                    }
                });
            }
        }
        finally
        {
            if (ReferenceEquals(_ocrCts, cts))
            {
                _ocrCts = null;
            }

            cts.Dispose();
        }
    }

    private void ApplyOcrDocument(OcrDocument document)
    {
        OcrProgress.IsVisible = false;
        OcrProgress.IsIndeterminate = false;
        _previewFailed = false;
        ImageOverlayText.IsVisible = false;
        ModelBox.IsEnabled = true;
        InputBox.IsEnabled = true;
        if (!document.HasText)
        {
            _ocrStatus = Strings.view_ocr_panel_layout_no_text_recognized.CurrentValue;
            _ocrStatusIsError = false;
            UpdateDirection();
            SetInputText(string.Empty);
            InputBox.PlaceholderText = Strings.view_translate_panel_view_axaml_no_text_recognized_you_can_type.CurrentValue;
            ShowOcrEmpty();
            return;
        }

        _ocrStatus = string.Format(Strings.view_translate_panel_view_axaml_recognition_complete_lines_ms.CurrentValue, document.LineCount, document.Elapsed.TotalMilliseconds);
        _ocrStatusIsError = false;
        InputBox.PlaceholderText = Strings.view_translate_panel_view_axaml_recognized_text_editable_before_retranslating.CurrentValue;
        UpdateDirection();
        SetInputText(document.Text);
        ScheduleTranslate(0);
    }

    private void ApplyOcrError(Exception error)
    {
        OcrProgress.IsVisible = false;
        OcrProgress.IsIndeterminate = false;
        ModelBox.IsEnabled = true;
        InputBox.IsEnabled = true;
        _ocrStatus = Strings.view_ocr_panel_layout_recognition_failed.CurrentValue;
        _ocrStatusIsError = true;
        _detectedDirection = string.Empty;
        UpdateDirection();
        InputBox.PlaceholderText = Strings.view_translate_panel_view_axaml_recognition_failed_click_retry_recognize_again.CurrentValue;
        SetInputText(string.Empty);
        _hasResult = false;
        _resultText = string.Empty;
        ResultText.Text = string.Empty;
        ResultText.IsVisible = false;
        ResultPlaceholder.Text = Strings.view_translate_panel_view_axaml_recognition_failed_cannot_translate.CurrentValue;
        ResultPlaceholder.IsVisible = true;
        StatusText.Classes.Set("error", true);
        StatusText.Text = string.Format(Strings.view_translate_panel_view_axaml_recognition_failed.CurrentValue, OcrErrorText.Hint(error));
        CopyButton.IsEnabled = false;
        PasteButton.IsEnabled = false;
        RetryButton.IsEnabled = true;
    }

    private void ShowOcrEmpty()
    {
        _hasResult = false;
        _resultText = string.Empty;
        ResultText.Text = string.Empty;
        ResultText.IsVisible = false;
        ResultPlaceholder.Text = Strings.view_translate_panel_view_axaml_no_text_recognized_type_above.CurrentValue;
        ResultPlaceholder.IsVisible = true;
        StatusText.Classes.Set("error", false);
        StatusText.Text = Strings.view_translate_panel_view_axaml_no_text_recognized_type_manually_retry.CurrentValue;
        CopyButton.IsEnabled = false;
        PasteButton.IsEnabled = false;
        RetryButton.IsEnabled = true;
    }

    private void ScheduleTranslate(int delayMs)
    {
        if (_disposed || _context is null || _pool is null)
        {
            return;
        }

        CancelWork();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_context.CancellationToken);
        _workCts = cts;
        _ = RunWorkAsync(delayMs, cts);
    }

    private async Task RunWorkAsync(int delayMs, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, token).ConfigureAwait(true);
            }

            if (!token.IsCancellationRequested)
            {
                await TranslateCurrentAsync(token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Warn($"翻译任务异常：{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_workCts, cts))
            {
                _workCts = null;
            }

            cts.Dispose();
        }
    }

    private async Task TranslateCurrentAsync(CancellationToken token)
    {
        var pool = _pool;
        if (pool is null || _disposed)
        {
            return;
        }

        var text = (InputBox.Text ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            ShowIdle();
            return;
        }

        if (text.Length > TranslationPool.MaxInputLength)
        {
            ApplyError(string.Format(Strings.translation_text_too_long_characters_most_characters.CurrentValue, text.Length, TranslationPool.MaxInputLength));
            return;
        }

        if (ProviderBox.SelectedItem is not TranslationProvider provider)
        {
            ShowIdle();
            return;
        }

        var sourceIndex = Math.Clamp(SourceBox.SelectedIndex, 0, LanguageCatalog.SourceOptions.Count - 1);
        var targetIndex = Math.Clamp(TargetBox.SelectedIndex, 0, LanguageCatalog.TargetOptions.Count - 1);
        var requestedSource = LanguageCatalog.SourceOptions[sourceIndex].Code;
        var requestedTargetOption = LanguageCatalog.TargetOptions[targetIndex].Code;

        var detected = LanguageCatalog.IsAuto(requestedSource) ? LanguageDetector.Detect(text) : requestedSource;
        var target = requestedTargetOption == LanguageCatalog.Auto
            ? LanguageCatalog.AutoTarget(detected, System.Globalization.CultureInfo.CurrentCulture)
            : requestedTargetOption;

        var showDirection = LanguageCatalog.IsAuto(requestedSource) || requestedTargetOption == LanguageCatalog.Auto;
        _detectedDirection = showDirection
            ? string.Format(Strings.view_translate_panel_view_axaml_detected.CurrentValue, LanguageCatalog.LabelOf(detected))
            : string.Empty;
        UpdateDirection();

        // 进入加载态：保留旧译文直到新结果返回，避免输入时卡片闪烁。
        StatusText.Classes.Set("error", false);
        _hasResult = false;
        CopyButton.IsEnabled = PasteButton.IsEnabled = false;
        ResultText.IsVisible = false;
        ResultPlaceholder.IsVisible = true;
        ResultPlaceholder.Text = Strings.view_translate_panel_view_axaml_translating.CurrentValue;
        StatusText.Text = provider.Name;
        RetryButton.IsEnabled = false;

        try
        {
            var outcome = await pool.TranslateAsync(text, requestedSource, target, provider, token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return;
            }

            Post(() =>
            {
                if (!token.IsCancellationRequested)
                {
                    ApplyOutcome(outcome, requestedSource, requestedTargetOption);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Warn($"翻译失败：{ex.Message}");
            if (!token.IsCancellationRequested)
            {
                Post(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        ApplyError(ex.Message);
                    }
                });
            }
        }
    }

    private void ApplyOutcome(TranslationOutcome outcome, string requestedSource, string requestedTarget)
    {
        _hasResult = true;
        _resultText = outcome.Text;
        ResultText.Text = outcome.Text;
        ResultText.IsVisible = true;
        ResultPlaceholder.IsVisible = false;
        CopyButton.IsEnabled = true;
        PasteButton.IsEnabled = true;
        RetryButton.IsEnabled = true;
        StatusText.Classes.Set("error", false);

        if (outcome.Passthrough)
        {
            var sameSelection = !LanguageCatalog.IsAuto(requestedSource)
                && LanguageCatalog.Normalize(requestedSource) == LanguageCatalog.Normalize(requestedTarget);
            StatusText.Text = sameSelection
                ? Strings.view_translate_panel_view_axaml_source_target_languages_same_no_translation.CurrentValue
                : string.Format(Strings.view_translate_panel_view_axaml_text_already_no_translation_needed.CurrentValue, LanguageCatalog.LabelOf(outcome.TargetLanguage));
            _detectedDirection = string.Format(Strings.view_translate_panel_view_axaml_detected.CurrentValue, LanguageCatalog.LabelOf(outcome.SourceLanguage));
            UpdateDirection();
            return;
        }

        var sourceText = LanguageCatalog.IsAuto(requestedSource)
            ? string.Format(Strings.view_translate_panel_view_axaml_detected_2.CurrentValue, LanguageCatalog.LabelOf(outcome.SourceLanguage))
            : LanguageCatalog.LabelOf(requestedSource);
        StatusText.Text = $"{sourceText} → {LanguageCatalog.LabelOf(outcome.TargetLanguage)} · {outcome.ProviderName} · {outcome.ElapsedMs} ms";
        _detectedDirection = LanguageCatalog.IsAuto(requestedSource)
            ? string.Format(Strings.view_translate_panel_view_axaml_detected.CurrentValue, LanguageCatalog.LabelOf(outcome.SourceLanguage))
            : string.Empty;
        UpdateDirection();
    }

    private void ApplyError(string message)
    {
        _hasResult = false;
        _resultText = string.Empty;
        ResultText.Text = string.Empty;
        ResultText.IsVisible = false;
        ResultPlaceholder.Text = Strings.view_translate_panel_view_axaml_translation_failed_retry_switch_providers.CurrentValue;
        ResultPlaceholder.IsVisible = true;
        StatusText.Classes.Set("error", true);
        StatusText.Text = message.StartsWith(Strings.view_translate_panel_view_axaml_translation_failed.CurrentValue, StringComparison.Ordinal) ? message : string.Format(Strings.translation_failed_with_message.CurrentValue, message);
        CopyButton.IsEnabled = false;
        PasteButton.IsEnabled = false;
        RetryButton.IsEnabled = true;
    }

    private void ShowIdle()
    {
        _hasResult = false;
        _resultText = string.Empty;
        ResultText.Text = string.Empty;
        ResultText.IsVisible = false;
        ResultPlaceholder.Text = Strings.view_translate_panel_view_axaml_translation_appears_here.CurrentValue;
        ResultPlaceholder.IsVisible = true;
        StatusText.Classes.Set("error", false);
        StatusText.Text = _pool?.ProviderCount == 0
            ? Strings.view_translate_panel_view_axaml_enable_translation_providers_extension_management_scree.CurrentValue
            : Strings.view_translate_panel_view_axaml_translates_automatically_after_typing.CurrentValue;
        _detectedDirection = string.Empty;
        UpdateDirection();
        CopyButton.IsEnabled = false;
        PasteButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        var context = _context;
        if (context is null)
        {
            return;
        }

        context.Close(_hasResult && _resultText.Length > 0
            ? new CommandAction.CopyText(_resultText)
            : new CommandAction.KeepOpen(Strings.view_translate_panel_view_axaml_no_translation_copy_yet.CurrentValue));
    }

    private void OnPasteClick(object? sender, RoutedEventArgs e)
    {
        var context = _context;
        if (context is null)
        {
            return;
        }

        context.Close(_hasResult && _resultText.Length > 0
            ? new CommandAction.PasteText(_resultText)
            : new CommandAction.KeepOpen(Strings.view_translate_panel_view_axaml_no_translation_paste_yet.CurrentValue));
    }

    private void OnRetryClick(object? sender, RoutedEventArgs e)
    {
        if (_imageSource is not null && string.IsNullOrWhiteSpace(InputBox.Text))
        {
            StartOcr();
            return;
        }

        if (!string.IsNullOrWhiteSpace(InputBox.Text))
        {
            ScheduleTranslate(0);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) =>
        _context?.Close(new CommandAction.KeepOpen(null));

    private void CancelWork()
    {
        var cts = _workCts;
        _workCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void CancelOcr()
    {
        var cts = _ocrCts;
        _ocrCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Post(Action action)
    {
        var context = _context;
        if (context is null)
        {
            return;
        }

        context.Dispatcher.Post(() =>
        {
            if (!_disposed)
            {
                action();
            }
        });
    }
}
