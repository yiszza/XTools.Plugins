using Screenshot.Services;
using System.Globalization;
using XTools.Contracts;
using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Localization;
using Screenshot.Ocr;
using Screenshot.Translation;

namespace Screenshot.Views;

public partial class TranslatePanelView : Component
{
    private const int SearchDebounceMs = 320;
    private const int EditDebounceMs = 380;

    private ILayoutContext? _context;
    private TranslationPool? _pool;
    private OcrEngine? _engine;
    private IPluginLogger? _log;
    private readonly ModelDialogState _modelDialog = new();
    private readonly Ref<Element> _inputRef = new();
    private CancellationTokenSource? _workCts, _ocrCts;
    private int _ocrGeneration;
    private bool _disposed, _searchHadText, _hasResult, _ocrStatusIsError, _statusError;
    private string _resultText = string.Empty, _ocrStatus = string.Empty, _detectedDirection = string.Empty;
    private OcrSource? _imageSource;
    private ImageSource? _previewImage;
    private bool _imageOverlayVisible, _ocrBusy, _imageVisible;
    private string _imageName = string.Empty, _imageSize = string.Empty, _imageOverlayText = string.Empty;

    private readonly string[] _sourceLabels = LanguageCatalog.SourceOptions.Select(o => o.Label).ToArray();
    private readonly string[] _targetLabels = LanguageCatalog.TargetOptions.Select(o => o.Label).ToArray();
    private readonly string[] _modelLabels = OcrEngine.Models.Select(m => m.Summary).ToArray();
    private string[] _providerNames = [];
    private List<TranslationProvider> _providers = [];
    private int _providerIndex, _sourceIndex, _targetIndex, _modelIndex;
    private string _titleText = Strings.view_translate_panel_view_axaml_translate.CurrentValue;
    private string _inputText = string.Empty, _inputPlaceholder = Strings.view_translate_panel_view_axaml_type_paste_text_translate.CurrentValue;
    private string _resultPlaceholder = Strings.view_translate_panel_view_axaml_translation_appears_here.CurrentValue;
    private string _statusText = string.Empty, _charCountText = string.Empty;
    private bool _resultVisible, _inputEnabled = true, _retryEnabled, _modelEnabled = true, _canCopyPaste;

    public Node RenderNodes() => Build();
    internal Action? RefreshRequested { get; set; }
    internal string InputText => _inputText;
    internal string ResultText => _resultText;
    internal string StatusMessage => _statusText;
    internal bool HasResult => _hasResult;

    private string ContentClass => _modelDialog.Visible ? "tr-content is-disabled" : "tr-content";
    private string DirectionClass => _ocrStatusIsError && _imageSource is not null ? "tr-direction is-error" : "tr-direction";
    private string CharCountClass => _inputText.Trim().Length > TranslationPool.MaxInputLength ? "tr-char-count is-error" : "tr-char-count";
    private string DirectionText => _imageSource is null ? _detectedDirection : (string.IsNullOrEmpty(_detectedDirection) ? _ocrStatus : $"{_ocrStatus} · {_detectedDirection}");
    private string StatusClass => _statusError ? "tr-status is-error" : "tr-status";

    internal void Initialize(ILayoutContext context, TranslationPool pool, OcrEngine engine, ParsedInput input, OcrSource? image, bool standalone)
    {
        PluginStyles.EnsureRegistered();
        _context = context; _pool = pool; _engine = engine; _log = context.Plugin.Log;
        _imageSource = image; _imageVisible = image is not null;
        _modelDialog.Attach(engine, action => context.Dispatcher.Post(action), () => { RefreshModel(); StartOcr(); });
        _modelDialog.Changed = RequestRender;
        RefreshProviders();
        pool.ProvidersChanged += OnProvidersChanged;

        _sourceIndex = 0; _targetIndex = 0;
        if (input.SourceHint is { } sourceHint)
        {
            var normalized = LanguageCatalog.Normalize(sourceHint);
            for (var i = 0; i < LanguageCatalog.SourceOptions.Count; i++) if (LanguageCatalog.SourceOptions[i].Code == normalized) { _sourceIndex = i; break; }
        }
        if ((input.TargetHint ?? context.Plugin.Storage.Get("translation.target")) is { } targetHint)
        {
            var normalized = LanguageCatalog.Normalize(targetHint);
            for (var i = 0; i < LanguageCatalog.TargetOptions.Count; i++) if (LanguageCatalog.TargetOptions[i].Code == normalized) { _targetIndex = i; break; }
        }
        RefreshModel();

        if (image is not null)
        {
            ShowPreview(image);
            UpdateCharCount();
            StartOcr();
        }
        else
        {
            _imageVisible = false; _inputEnabled = true;
            _inputPlaceholder = Strings.view_translate_panel_view_axaml_type_paste_text_translate.CurrentValue;
            if (!string.IsNullOrWhiteSpace(input.Text)) { SetInputText(input.Text); ScheduleTranslate(0); }
            else { UpdateCharCount(); ShowIdle(); }
        }
        if (standalone) _titleText = Strings.view_translate_panel_view_axaml_capture_translate.CurrentValue;
        RequestRender();
    }

    private void OnProvidersChanged() => _context?.Dispatcher.Post(RefreshProviders);

    internal void HandleSearchText(string text)
    {
        if (_disposed || _imageSource is not null) return;
        text ??= string.Empty;
        if (text.Length == 0)
        {
            if (_searchHadText) { _searchHadText = false; CancelWork(); SetInputText(string.Empty); ShowIdle(); }
            return;
        }
        _searchHadText = true;
        if (string.Equals(text, _inputText, StringComparison.Ordinal)) return;
        SetInputText(text); ScheduleTranslate(SearchDebounceMs);
    }

    internal void ShowActionWarning(string message)
    {
        if (_disposed) return;
        _statusError = true; _statusText = message; RequestRender();
    }

    internal void Detach()
    {
        if (_disposed) return;
        _disposed = true;
        _modelDialog.Dispose();
        _ocrGeneration++;
        CancelWork(); CancelOcr();
        if (_pool is not null) _pool.ProvidersChanged -= OnProvidersChanged;
        RefreshRequested = null;
    }

    private void RefreshProviders()
    {
        if (_disposed || _pool is null) return;
        var previousId = _providers.ElementAtOrDefault(_providerIndex)?.Id;
        _providers = _pool.EnabledProviders.ToList();
        _providerNames = _providers.Select(p => p.Name).ToArray();
        _providerIndex = Math.Max(0, _providers.FindIndex(p => p.Id == previousId));
        if (_providerNames.Length == 0) _providerIndex = 0;

        if (string.IsNullOrWhiteSpace(_inputText))
        {
            if (_imageSource is null) ShowIdle();
            RequestRender();
            return;
        }
        CancelWork(); ShowIdle();
        _retryEnabled = _providers.Count > 0;
        if (_providers.Count > 0) _statusText = Strings.view_translate_panel_view_axaml_providers_updated_click_retry_translate_new.CurrentValue;
        RequestRender();
    }

    private void RefreshModel()
    {
        if (_engine is not { } engine) return;
        _modelIndex = Math.Max(0, OcrEngine.Models.ToList().IndexOf(engine.CurrentModel));
        RequestRender();
    }

    private void ShowPreview(OcrSource source)
    {
        _imageName = source.DisplayName;
        try
        {
            _previewImage = ImageSource.FromBytes(source.ReadAllBytes());
            using var decoded = ImageDecoder.Load(source);
            _imageSize = $"{decoded.Width} × {decoded.Height} px";
            _imageOverlayVisible = false;
        }
        catch (Exception ex)
        {
            _log?.Warn($"图片预览失败：{ex.Message}");
            _previewImage = null; _imageSize = string.Empty; _imageOverlayVisible = true;
            _imageOverlayText = Strings.view_translate_panel_view_axaml_could_not_preview_image.CurrentValue;
            _imageOverlayVisible = true;
        }
        RequestRender();
    }

    private void SetInputText(string text) { _inputText = text ?? string.Empty; UpdateCharCount(); }
    private void UpdateCharCount()
    {
        var length = _inputText.Trim().Length;
        _charCountText = $"{length} / {TranslationPool.MaxInputLength}";
        RequestRender();
    }

    private void OnInputChanged(InputEvent e)
    {
        if (_disposed || !_inputEnabled) return;
        _inputText = e.Value ?? string.Empty;
        UpdateCharCount();
        if (string.IsNullOrWhiteSpace(_inputText)) { CancelWork(); ShowIdle(); }
        else ScheduleTranslate(EditDebounceMs);
    }

    private void OnRootKeyDown(KeyEvent e)
    {
        if (e.Key == "Enter" && (e.Modifiers & KeyModifiers.Control) != 0 && !string.IsNullOrWhiteSpace(_inputText))
        {
            e.PreventDefault(); e.StopPropagation(); ScheduleTranslate(0);
        }
        else if (e.Key == "Escape") { e.PreventDefault(); _context?.Close(new CommandAction.KeepOpen(null)); }
    }

    private void OnProviderSelected(int index) { if (index >= 0 && index < _providers.Count) { _providerIndex = index; RetryTranslate(); } }
    private void OnSourceSelected(int index) { if (index >= 0 && index < LanguageCatalog.SourceOptions.Count) { _sourceIndex = index; RetryTranslate(); } }
    private void OnTargetSelected(int index) { if (index >= 0 && index < LanguageCatalog.TargetOptions.Count) { _targetIndex = index; RetryTranslate(); } }
    private void RetryTranslate() { if (!string.IsNullOrWhiteSpace(_inputText)) ScheduleTranslate(0); }

    private void OnModelSelected(int index) { if (!_disposed && _engine is not null && index >= 0 && index < OcrEngine.Models.Count) _modelDialog.Request(OcrEngine.Models[index]); }

    private void StartOcr()
    {
        var context = _context; var engine = _engine; var source = _imageSource;
        if (_disposed || context is null || engine is null || source is null) return;
        CancelWork(); CancelOcr();
        var generation = ++_ocrGeneration;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        _ocrCts = cts;
        _ocrStatus = Strings.view_translate_panel_view_axaml_recognizing_image.CurrentValue;
        _ocrStatusIsError = false; _detectedDirection = string.Empty;
        _ocrBusy = true; _modelEnabled = false; _inputEnabled = false;
        _inputPlaceholder = Strings.view_translate_panel_view_axaml_recognizing_text_image.CurrentValue;
        SetInputText(string.Empty); ShowIdle();
        _statusText = Strings.view_translate_panel_view_axaml_recognizing_text_image.CurrentValue;
        _resultPlaceholder = Strings.view_translate_panel_view_axaml_translates_automatically_after_recognition.CurrentValue;
        RequestRender();
        _ = RunOcrAsync(source, engine, cts, generation);
    }

    private async Task RunOcrAsync(OcrSource source, OcrEngine engine, CancellationTokenSource cts, int generation)
    {
        var token = cts.Token;
        try
        {
            var document = await Task.Run(() => { using var bitmap = ImageDecoder.Load(source); var image = ImageDecoder.ToBgra32(bitmap); return engine.Recognize(image, token); }, token).ConfigureAwait(false);
            if (!token.IsCancellationRequested) Post(() => { if (_ocrGeneration == generation && !token.IsCancellationRequested) ApplyOcrDocument(document); });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Error("图片文字识别失败。", ex);
            if (!token.IsCancellationRequested) Post(() => { if (_ocrGeneration == generation && !token.IsCancellationRequested) ApplyOcrError(ex); });
        }
        finally { if (ReferenceEquals(_ocrCts, cts)) _ocrCts = null; cts.Dispose(); }
    }

    private void ApplyOcrDocument(OcrDocument document)
    {
        _ocrBusy = false; _imageOverlayVisible = false; _modelEnabled = true; _inputEnabled = true;
        if (!document.HasText)
        {
            _ocrStatus = Strings.view_ocr_panel_layout_no_text_recognized.CurrentValue; _ocrStatusIsError = false;
            SetInputText(string.Empty);
            _inputPlaceholder = Strings.view_translate_panel_view_axaml_no_text_recognized_you_can_type.CurrentValue;
            ShowOcrEmpty(); return;
        }
        _ocrStatus = string.Format(Strings.view_translate_panel_view_axaml_recognition_complete_lines_ms.CurrentValue, document.LineCount, document.Elapsed.TotalMilliseconds);
        _ocrStatusIsError = false;
        _inputPlaceholder = Strings.view_translate_panel_view_axaml_recognized_text_editable_before_retranslating.CurrentValue;
        SetInputText(document.Text); ScheduleTranslate(0); RequestRender();
    }

    private void ApplyOcrError(Exception error)
    {
        _ocrBusy = false; _modelEnabled = true; _inputEnabled = true;
        _ocrStatus = Strings.view_ocr_panel_layout_recognition_failed.CurrentValue; _ocrStatusIsError = true; _detectedDirection = string.Empty;
        _inputPlaceholder = Strings.view_translate_panel_view_axaml_recognition_failed_click_retry_recognize_again.CurrentValue;
        SetInputText(string.Empty);
        _hasResult = false; _resultText = string.Empty; _resultVisible = false;
        _resultPlaceholder = Strings.view_translate_panel_view_axaml_recognition_failed_cannot_translate.CurrentValue;
        _statusError = true; _statusText = string.Format(Strings.view_translate_panel_view_axaml_recognition_failed.CurrentValue, OcrErrorText.Hint(error));
        _canCopyPaste = false; _retryEnabled = true; RequestRender();
    }

    private void ShowOcrEmpty()
    {
        _hasResult = false; _resultText = string.Empty; _resultVisible = false;
        _resultPlaceholder = Strings.view_translate_panel_view_axaml_no_text_recognized_type_above.CurrentValue;
        _statusError = false; _statusText = Strings.view_translate_panel_view_axaml_no_text_recognized_type_manually_retry.CurrentValue;
        _canCopyPaste = false; _retryEnabled = true; RequestRender();
    }

    internal void ScheduleTranslate(int delayMs)
    {
        if (_disposed || _context is null || _pool is null) return;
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
            if (delayMs > 0) await Task.Delay(delayMs, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested) await TranslateCurrentAsync(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log?.Warn($"翻译任务异常：{ex.Message}"); }
        finally { if (ReferenceEquals(_workCts, cts)) _workCts = null; cts.Dispose(); }
    }

    private async Task TranslateCurrentAsync(CancellationToken token)
    {
        var pool = _pool; if (pool is null || _disposed) return;
        var text = _inputText.Trim();
        if (text.Length == 0) { ShowIdle(); return; }
        if (text.Length > TranslationPool.MaxInputLength) { ApplyError(string.Format(Strings.translation_text_too_long_characters_most_characters.CurrentValue, text.Length, TranslationPool.MaxInputLength)); return; }
        if (_providers.Count == 0 || _providerIndex < 0 || _providerIndex >= _providers.Count) { ShowIdle(); return; }
        var provider = _providers[_providerIndex];

        var requestedSource = LanguageCatalog.SourceOptions[Math.Clamp(_sourceIndex, 0, LanguageCatalog.SourceOptions.Count - 1)].Code;
        var requestedTargetOption = LanguageCatalog.TargetOptions[Math.Clamp(_targetIndex, 0, LanguageCatalog.TargetOptions.Count - 1)].Code;
        var detected = LanguageCatalog.IsAuto(requestedSource) ? LanguageDetector.Detect(text) : requestedSource;
        var target = requestedTargetOption == LanguageCatalog.Auto ? LanguageCatalog.AutoTarget(detected, CultureInfo.CurrentCulture) : requestedTargetOption;
        _detectedDirection = (LanguageCatalog.IsAuto(requestedSource) || requestedTargetOption == LanguageCatalog.Auto)
            ? string.Format(Strings.view_translate_panel_view_axaml_detected.CurrentValue, LanguageCatalog.LabelOf(detected)) : string.Empty;

        _statusError = false; _hasResult = false; _canCopyPaste = false; _resultVisible = false;
        _resultPlaceholder = Strings.view_translate_panel_view_axaml_translating.CurrentValue;
        _statusText = provider.Name; _retryEnabled = false;
        RequestRender();

        try
        {
            var outcome = await pool.TranslateAsync(text, requestedSource, target, provider, token).ConfigureAwait(false);
            if (!token.IsCancellationRequested) Post(() => { if (!token.IsCancellationRequested) ApplyOutcome(outcome, requestedSource, requestedTargetOption); });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Warn($"翻译失败：{ex.Message}");
            if (!token.IsCancellationRequested) Post(() => { if (!token.IsCancellationRequested) ApplyError(ex.Message); });
        }
    }

    private void ApplyOutcome(TranslationOutcome outcome, string requestedSource, string requestedTarget)
    {
        _hasResult = true; _resultText = outcome.Text; _resultVisible = true; _canCopyPaste = true; _retryEnabled = true; _statusError = false;
        if (outcome.Passthrough)
        {
            var sameSelection = !LanguageCatalog.IsAuto(requestedSource) && LanguageCatalog.Normalize(requestedSource) == LanguageCatalog.Normalize(requestedTarget);
            _statusText = sameSelection ? Strings.view_translate_panel_view_axaml_source_target_languages_same_no_translation.CurrentValue : string.Format(Strings.view_translate_panel_view_axaml_text_already_no_translation_needed.CurrentValue, LanguageCatalog.LabelOf(outcome.TargetLanguage));
            _detectedDirection = string.Format(Strings.view_translate_panel_view_axaml_detected.CurrentValue, LanguageCatalog.LabelOf(outcome.SourceLanguage));
            RequestRender(); return;
        }
        var sourceText = LanguageCatalog.IsAuto(requestedSource) ? string.Format(Strings.view_translate_panel_view_axaml_detected_2.CurrentValue, LanguageCatalog.LabelOf(outcome.SourceLanguage)) : LanguageCatalog.LabelOf(requestedSource);
        _statusText = $"{sourceText} → {LanguageCatalog.LabelOf(outcome.TargetLanguage)} · {outcome.ProviderName} · {outcome.ElapsedMs} ms";
        _detectedDirection = LanguageCatalog.IsAuto(requestedSource) ? string.Format(Strings.view_translate_panel_view_axaml_detected.CurrentValue, LanguageCatalog.LabelOf(outcome.SourceLanguage)) : string.Empty;
        RequestRender();
    }

    private void ApplyError(string message)
    {
        _hasResult = false; _resultText = string.Empty; _resultVisible = false;
        _resultPlaceholder = Strings.view_translate_panel_view_axaml_translation_failed_retry_switch_providers.CurrentValue;
        _statusError = true;
        _statusText = message.StartsWith(Strings.view_translate_panel_view_axaml_translation_failed.CurrentValue, StringComparison.Ordinal) ? message : string.Format(Strings.translation_failed_with_message.CurrentValue, message);
        _canCopyPaste = false; _retryEnabled = true; RequestRender();
    }

    private void ShowIdle()
    {
        _hasResult = false; _resultText = string.Empty; _resultVisible = false;
        _resultPlaceholder = Strings.view_translate_panel_view_axaml_translation_appears_here.CurrentValue;
        _statusError = false;
        _statusText = _pool?.ProviderCount == 0 ? Strings.view_translate_panel_view_axaml_enable_translation_providers_extension_management_scree.CurrentValue : Strings.view_translate_panel_view_axaml_translates_automatically_after_typing.CurrentValue;
        _detectedDirection = string.Empty; _canCopyPaste = false; _retryEnabled = false;
        RequestRender();
    }

    private void OnCopyClick(PointerEvent e) => _context?.Close(_hasResult && _resultText.Length > 0 ? new CommandAction.CopyText(_resultText) : new CommandAction.KeepOpen(Strings.view_translate_panel_view_axaml_no_translation_copy_yet.CurrentValue));
    private void OnPasteClick(PointerEvent e) => _context?.Close(_hasResult && _resultText.Length > 0 ? new CommandAction.PasteText(_resultText) : new CommandAction.KeepOpen(Strings.view_translate_panel_view_axaml_no_translation_paste_yet.CurrentValue));

    private void OnRetryClick(PointerEvent e)
    {
        if (_imageSource is not null && string.IsNullOrWhiteSpace(_inputText)) StartOcr();
        else if (!string.IsNullOrWhiteSpace(_inputText)) ScheduleTranslate(0);
    }

    private void OnCloseClick(PointerEvent e) => _context?.Close(new CommandAction.KeepOpen(null));
    private void OnModelCancelClick(PointerEvent e) => _modelDialog.Cancel();
    private void OnModelConfirmClick(PointerEvent e) => _modelDialog.Confirm();
    private void OnModelDialogKeyDown(KeyEvent e) { if (e.Key == "Escape") { e.PreventDefault(); e.StopPropagation(); _modelDialog.Cancel(); } }

    private void CancelWork() { var cts = _workCts; _workCts = null; try { cts?.Cancel(); } catch (ObjectDisposedException) { } }
    private void CancelOcr() { var cts = _ocrCts; _ocrCts = null; try { cts?.Cancel(); } catch (ObjectDisposedException) { } }
    private void Post(Action action) => _context?.Dispatcher.Post(() => { if (!_disposed) action(); });
    private void RequestRender() { if (!_disposed) RefreshRequested?.Invoke(); }
}
