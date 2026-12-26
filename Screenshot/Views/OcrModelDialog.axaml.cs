using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Screenshot.Localization;
using Screenshot.Ocr;

namespace Screenshot.Views;

/// <summary>Shared inline dialog for launcher layouts and standalone screenshot windows.</summary>
internal sealed partial class OcrModelDialog : UserControl, IDisposable
{
    private OcrEngine? _engine;
    private Control _content = null!;
    private TextBlock _notice = null!;
    private Action _refresh = null!;
    private Action _switched = null!;
    private OcrModelInfo? _requested;
    private CancellationTokenSource? _operation;
    private bool _allowDownloadOnClick;

    public OcrModelDialog() => InitializeComponent();

    public void Attach(OcrEngine engine, Control content, TextBlock notice, Action refresh, Action switched)
    {
        _engine = engine;
        _content = content;
        _notice = notice;
        _refresh = refresh;
        _switched = switched;
        engine.ModelChanged += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        if (_engine is null) return;
        _notice.IsVisible = _engine.MissingPreference != null;
        if (_engine.MissingPreference is { } missing)
            _notice.Text = string.Format(Strings.ocr_model_fallback.CurrentValue, missing.Name);
        _refresh();
    }

    public void Request(OcrModelInfo model)
    {
        if (_engine is null || _requested != null || model == _engine.CurrentModel) return;
        _requested = model;
        _content.IsEnabled = false;
        IsVisible = true;
        if (_engine.NeedsDownload(model)) AskToDownload(model);
        else RunSwitch(allowDownload: false);
    }

    private void AskToDownload(OcrModelInfo model)
    {
        ShowPrompt(Strings.ocr_model_missing.CurrentValue,
            string.Format(Strings.ocr_model_prompt.CurrentValue, model.Name, model.Package!.DownloadMiB),
            Strings.ocr_model_download.CurrentValue, allowDownloadOnClick: true);
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => RunSwitch(_allowDownloadOnClick);

    private async void RunSwitch(bool allowDownload)
    {
        if (_engine is null || _requested is not { } model || _operation != null) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        ConfirmDownload.IsVisible = false;
        CancelDownload.IsEnabled = true;
        CancelDownload.Focus();
        DialogMessage.IsVisible = false;
        ProgressRow.IsVisible = true;
        ShowProgress(model, allowDownload ? 0 : 100);
        var progress = new Progress<int>(value =>
        {
            if (_operation == operation) ShowProgress(model, value);
        });

        bool switched;
        try
        {
            switched = await _engine.TrySwitchAsync(model, allowDownload, progress, operation.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (operation.IsCancellationRequested) Close();
            else
            {
                ShowPrompt(Strings.ocr_model_failed.CurrentValue,
                    string.Format(Strings.ocr_model_retry_hint.CurrentValue, model.Name),
                    Strings.view_translate_panel_view_axaml_retry.CurrentValue, allowDownload);
            }
            return;
        }
        finally { _operation = null; }

        if (_engine is null) return;
        if (switched)
        {
            Close();
            _switched();
        }
        else if (operation.IsCancellationRequested) Close();
        else AskToDownload(model);
    }

    private void ShowPrompt(string title, string message, string action, bool allowDownloadOnClick)
    {
        _allowDownloadOnClick = allowDownloadOnClick;
        CancelDownload.IsEnabled = true;
        DownloadProgress.IsIndeterminate = false;
        ProgressRow.IsVisible = false;
        DialogTitle.Text = title;
        DialogMessage.Text = message;
        DialogMessage.IsVisible = true;
        ConfirmDownload.Content = action;
        ConfirmDownload.IsVisible = true;
        CancelDownload.Focus();
    }

    private void ShowProgress(OcrModelInfo model, int percent)
    {
        var loading = percent == 100;
        DialogTitle.Text = string.Format(loading ? Strings.ocr_model_loading.CurrentValue
            : Strings.ocr_model_downloading.CurrentValue, model.Name);
        DownloadProgress.IsIndeterminate = loading;
        DownloadProgress.Value = percent;
        PercentText.Text = loading ? "" : $"{percent}%";
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Cancel();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Cancel();

    private void Cancel()
    {
        if (_operation is null) Close();
        else
        {
            CancelDownload.IsEnabled = false;
            _operation.Cancel();
        }
    }

    private void Close()
    {
        _requested = null;
        DownloadProgress.IsIndeterminate = false;
        IsVisible = false;
        _content.IsEnabled = true;
        Refresh();
    }

    public void Dispose()
    {
        if (_engine != null) _engine.ModelChanged -= Refresh;
        _engine = null;
        _operation?.Cancel();
    }
}
