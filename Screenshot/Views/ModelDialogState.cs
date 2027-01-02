using AwAUI.Graphics;
using AwAUI.UI;
using Screenshot.Localization;
using Screenshot.Ocr;

namespace Screenshot.Views;

/// <summary>共享的 OCR 模型下载/切换确认状态；视觉节点在各宿主 .awaui 中使用 md-* CSS 类声明。</summary>
internal sealed class ModelDialogState : IDisposable
{
    private OcrEngine? _engine;
    private Action? _switched;
    private Action<Action>? _postUi;
    private OcrModelInfo? _requested;
    private CancellationTokenSource? _operation;
    private bool _allowDownloadOnClick;
    private bool _disposed;

    public bool Visible { get; private set; }
    public string DialogTitle { get; private set; } = string.Empty;
    public string DialogMessage { get; private set; } = string.Empty;
    public bool MessageVisible { get; private set; }
    public bool ProgressVisible { get; private set; }
    public string PercentText { get; private set; } = string.Empty;
    public double Percent { get; private set; }
    public bool ConfirmVisible { get; private set; } = true;
    public string ConfirmText { get; private set; } = string.Empty;
    public bool CancelEnabled { get; private set; } = true;
    public string NoticeText { get; private set; } = string.Empty;
    public bool NoticeVisible { get; private set; }

    public Action? Changed { get; set; }

    public void Attach(OcrEngine engine, Action<Action> postUi, Action? switched = null)
    {
        _engine = engine;
        _postUi = postUi;
        _switched = switched;
        engine.ModelChanged += OnEngineModelChanged;
        RefreshNotice();
    }

    private void OnEngineModelChanged() => Post(() => { RefreshNotice(); Changed?.Invoke(); });

    public void RefreshNotice()
    {
        if (_engine is null) return;
        NoticeVisible = _engine.MissingPreference is not null;
        NoticeText = _engine.MissingPreference is { } missing
            ? string.Format(Strings.ocr_model_fallback.CurrentValue, missing.Name)
            : string.Empty;
    }

    public void Request(OcrModelInfo model)
    {
        if (_engine is null || _requested is not null || model == _engine.CurrentModel) return;
        _requested = model;
        Visible = true;
        if (_engine.NeedsDownload(model)) AskToDownload(model);
        else _ = RunSwitchAsync(allowDownload: false);
        Changed?.Invoke();
    }

    public void Confirm() => _ = RunSwitchAsync(_allowDownloadOnClick);

    public void Cancel()
    {
        if (_operation is null) Close();
        else { CancelEnabled = false; Changed?.Invoke(); _operation.Cancel(); }
    }

    private void AskToDownload(OcrModelInfo model)
    {
        _allowDownloadOnClick = true;
        CancelEnabled = true;
        ProgressVisible = false;
        DialogTitle = Strings.ocr_model_missing.CurrentValue;
        DialogMessage = string.Format(Strings.ocr_model_prompt.CurrentValue, model.Name, model.Package!.DownloadMiB);
        MessageVisible = true;
        ConfirmText = Strings.ocr_model_download.CurrentValue;
        ConfirmVisible = true;
        Changed?.Invoke();
    }

    private async Task RunSwitchAsync(bool allowDownload)
    {
        if (_engine is null || _requested is not { } model || _operation is not null) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        ConfirmVisible = false;
        CancelEnabled = true;
        MessageVisible = false;
        ProgressVisible = true;
        ShowProgress(model, allowDownload ? 0 : 100);
        Changed?.Invoke();
        var progress = new Progress<int>(value => { if (ReferenceEquals(_operation, operation)) { ShowProgress(model, value); Changed?.Invoke(); } });

        bool switched;
        try
        {
            switched = await _engine.TrySwitchAsync(model, allowDownload, progress, operation.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _operation = null;
            if (operation.IsCancellationRequested) Post(Close);
            else Post(() => ShowPrompt(Strings.ocr_model_failed.CurrentValue, string.Format(Strings.ocr_model_retry_hint.CurrentValue, model.Name), Strings.view_translate_panel_view_axaml_retry.CurrentValue, allowDownload));
            return;
        }

        _operation = null;
        if (_engine is null || _disposed) return;
        if (switched)
        {
            Post(() => { Close(); _switched?.Invoke(); });
        }
        else if (operation.IsCancellationRequested) Post(Close);
        else Post(() => AskToDownload(model));
    }

    private void ShowPrompt(string title, string message, string action, bool allowDownloadOnClick)
    {
        _allowDownloadOnClick = allowDownloadOnClick;
        CancelEnabled = true;
        ProgressVisible = false;
        DialogTitle = title;
        DialogMessage = message;
        MessageVisible = true;
        ConfirmText = action;
        ConfirmVisible = true;
        Changed?.Invoke();
    }

    public void DrawProgress(DrawingSurfacePaintContext context)
    {
        var b = context.ContentBox;
        context.DrawingContext.FillRoundRect(new AwAUI.RoundRect(new AwAUI.Rect(b.X, b.Y, b.Width, b.Height), 3), AwAUI.Color.FromRgb(60, 64, 72));
        var fill = (float)(b.Width * Math.Clamp(Percent, 0, 100) / 100.0);
        if (fill > 0) context.DrawingContext.FillRoundRect(new AwAUI.RoundRect(new AwAUI.Rect(b.X, b.Y, fill, b.Height), 3), AwAUI.Color.FromRgb(0, 103, 192));
    }

    private void ShowProgress(OcrModelInfo model, int percent)
    {
        var loading = percent == 100;
        DialogTitle = string.Format(loading ? Strings.ocr_model_loading.CurrentValue : Strings.ocr_model_downloading.CurrentValue, model.Name);
        Percent = percent;
        PercentText = loading ? string.Empty : $"{percent}%";
    }

    private void Close()
    {
        _requested = null;
        Visible = false;
        ProgressVisible = false;
        RefreshNotice();
        Changed?.Invoke();
    }

    private void Post(Action action)
    {
        if (_disposed) return;
        if (_postUi is { } post) post(action); else action();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_engine is not null) _engine.ModelChanged -= OnEngineModelChanged;
        _engine = null;
        _operation?.Cancel();
    }
}
