using System.Drawing.Imaging;
using XTools.Contracts;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Localization;
using Screenshot.Ocr;
using Screenshot.Services;
using DrawingBitmap = System.Drawing.Bitmap;

namespace Screenshot.Views;

public partial class OcrPanelView : Component
{
    private enum StatusKind { Working, Success, Warning, Error }

    private readonly ILayoutContext _context;
    private readonly OcrEngine _engine;
    private readonly IPluginLogger _log;
    private readonly Ref<Element> _rootRef = new();
    private readonly Ref<Element> _outputRef = new();
    private readonly ModelDialogState _modelDialog = new();
    private CancellationTokenSource? _cts;
    private OcrSource? _source;
    private OcrDocument? _document;
    private (string Lines, string Merged)? _mergeSnapshot;
    private DrawingBitmap? _systemBitmap;
    private Bitmap? _previewBitmap;
    private int _imageWidth, _imageHeight;
    private string _original = string.Empty;
    private string _outputText = string.Empty;
    private string _sourceName = string.Empty;
    private string _dimensions = string.Empty;
    private string _statusIcon = "\uE916";
    private string _statusChipText = string.Empty;
    private string _statusTone = "normal";
    private string _elapsed = string.Empty;
    private string _countText = string.Empty;
    private string _emptyTitle = string.Empty, _emptyHint = string.Empty, _emptyIcon = "\uEB9F";
    private string _pendingModel = string.Empty;
    private string _switchPrompt = string.Empty;
    private string _zoomLabel = "100%";
    private bool _outputVisible, _emptyHintVisible, _progressVisible, _retryVisible, _restoreVisible;
    private bool _modelPickerEnabled = true, _zoomInEnabled = true, _zoomOutEnabled = true, _merge;
    private bool _hasImage, _actionsEnabled, _disposed;
    private double _zoomScale = 1.0;
    private int _selectedLine = -1;

    internal OcrPanelView(ILayoutContext context, OcrEngine engine, OcrSource? source)
    {
        PluginStyles.EnsureRegistered();
        _context = context;
        _engine = engine;
        _log = context.Plugin.Log;
        _sourceName = source?.DisplayName ?? Strings.ocr_source_clipboard_image.CurrentValue;
        _modelDialog.Attach(engine, action => _context.Dispatcher.Post(action), () =>
        {
            if (_source is { } current) BeginRecognition(current);
        });
        _modelDialog.Changed = RequestRender;
        if (source is not null)
        {
            ShowPreview(source);
            BeginRecognition(source);
        }
        else
        {
            ShowState(Strings.view_ocr_panel_layout_reading.CurrentValue, Strings.view_ocr_panel_layout_reading_clipboard.CurrentValue, string.Empty, StatusKind.Working);
        }
    }

    public Node RenderNodes() => Build();
    internal Action? RefreshRequested { get; set; }
    internal string OutputText => _outputText;
    internal string StatusText => _statusChipText;
    internal bool HasActions => _actionsEnabled;
    internal bool MergeEnabled => _merge;
    internal ModelDialogState ModelDialog => _modelDialog;

    internal void StartView()
    {
        if (_source is null) _context.Dispatcher.Post(() => { if (!_disposed) _ = ReadClipboardAsync(); });
    }

    private string ContentClass => _modelDialog.Visible ? "ocr-content is-disabled" : "ocr-content";
    private string StatusIconClass => $"ocr-status-icon is-{_statusTone}";
    private string ModelPickerClass => "ocr-model-picker";
    private string ModelButtonClass(string id) => _engine.CurrentModel.Id == id ? "ocr-model-btn is-active" : "ocr-model-btn";

    internal void ShowActionWarning(string message)
    {
        _elapsed = string.Empty;
        SetStatus(message, StatusKind.Warning);
        RequestRender();
    }

    private void SetStatus(string message, StatusKind kind)
    {
        _statusChipText = message;
        (_statusIcon, _statusTone) = kind switch
        {
            StatusKind.Success => ("\uE73E", "success"),
            StatusKind.Error => ("\uE783", "error"),
            StatusKind.Warning => ("\uE7BA", "warning"),
            _ => ("\uE916", "normal"),
        };
        RequestRender();
    }

    private void ShowState(string status, string title, string hint, StatusKind kind)
    {
        var busy = kind == StatusKind.Working;
        _elapsed = string.Empty; _countText = string.Empty;
        _emptyTitle = title; _emptyHint = hint; _emptyHintVisible = hint.Length > 0;
        _emptyIcon = kind == StatusKind.Error ? "\uE783" : "\uEB9F";
        _progressVisible = busy;
        _retryVisible = !busy && _source is null;
        _emptyTitle = title;
        _outputVisible = false;
        _restoreVisible = false;
        _modelPickerEnabled = !busy;
        SetActionsEnabled(false);
        SetStatus(status, kind);
        RequestRender();
    }

    private void SetActionsEnabled(bool enabled)
    {
        _actionsEnabled = enabled;
        RequestRender();
    }

    private async Task ReadClipboardAsync()
    {
        ShowState(Strings.view_ocr_panel_layout_reading.CurrentValue, Strings.view_ocr_panel_layout_reading_clipboard.CurrentValue, "", StatusKind.Working);
        try
        {
            var clipboard = _rootRef.Current?.Root?.Platform?.Clipboard;
            using var bitmap = clipboard is null ? null : await clipboard.GetImageAsync();
            if (_disposed) return;
            if (bitmap is not null)
            {
                var png = ToPngBytes(bitmap);
                var source = OcrSource.FromBytes(png, Strings.ocr_source_clipboard_image.CurrentValue);
                ShowPreview(source);
                BeginRecognition(source);
                return;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"读取剪贴板图片失败：{ex.Message}");
        }

        if (!_disposed)
            ShowState(Strings.view_ocr_panel_layout_no_image.CurrentValue, Strings.view_ocr_panel_layout_no_image_clipboard.CurrentValue, Strings.view_ocr_panel_layout_copy_image_retry_open_image_file.CurrentValue, StatusKind.Warning);
    }

    private static byte[] ToPngBytes(Bitmap awaBitmap)
    {
        using var bitmap = new DrawingBitmap(awaBitmap.Width, awaBitmap.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var rgba = awaBitmap.ToRgbaUnpremultiplied();
        var data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try
        {
            var row = new byte[bitmap.Width * 4];
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var si = ((y * bitmap.Width) + x) * 4;
                    row[x * 4] = rgba[si + 2]; row[x * 4 + 1] = rgba[si + 1]; row[x * 4 + 2] = rgba[si]; row[x * 4 + 3] = rgba[si + 3];
                }
                Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
            }
        }
        finally { bitmap.UnlockBits(data); }
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private void ShowPreview(OcrSource source)
    {
        _sourceName = source.DisplayName;
        try
        {
            _previewBitmap?.Dispose();
            _systemBitmap?.Dispose();
            _systemBitmap = ImageDecoder.Load(source);
            _imageWidth = _systemBitmap.Width; _imageHeight = _systemBitmap.Height;
            _previewBitmap = ConvertToAwaBitmap(_systemBitmap);
            _hasImage = true;
            _dimensions = $"{_imageWidth} × {_imageHeight} px";
            FitImage();
            RequestRender();
        }
        catch (Exception ex)
        {
            _log.Warn($"图片预览失败：{ex.Message}");
        }
    }

    private static Bitmap ConvertToAwaBitmap(DrawingBitmap source)
    {
        var w = source.Width; var h = source.Height;
        var data = source.LockBits(new System.Drawing.Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var rgba = new byte[w * h * 4];
            var row = new byte[w * 4];
            for (var y = 0; y < h; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (var x = 0; x < w; x++)
                {
                    rgba[((y * w) + x) * 4] = row[x * 4 + 2];
                    rgba[((y * w) + x) * 4 + 1] = row[x * 4 + 1];
                    rgba[((y * w) + x) * 4 + 2] = row[x * 4];
                    rgba[((y * w) + x) * 4 + 3] = 255;
                }
            }
            return Bitmap.FromRgbaUnpremultiplied(rgba, new AwAUI.PixelSize(w, h), AwAUI.Graphics.PixelFormat.Rgba8888);
        }
        finally { source.UnlockBits(data); }
    }

    internal void BeginRecognition(OcrSource source)
    {
        _source = source;
        _cts?.Cancel(); _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(_context.CancellationToken);
        _document = null; _mergeSnapshot = null; _merge = false; _selectedLine = -1;
        ShowState(Strings.view_ocr_panel_layout_recognizing.CurrentValue, Strings.view_ocr_panel_layout_extracting_text.CurrentValue, _engine.CurrentModel.Name + Strings.view_ocr_panel_layout_local_recognition.CurrentValue, StatusKind.Working);
        _ = RecognizeAsync(source, _cts);
    }

    private async Task RecognizeAsync(OcrSource source, CancellationTokenSource cts)
    {
        var cancellationToken = cts.Token;
        try
        {
            var document = await Task.Run(() =>
            {
                using var bitmap = ImageDecoder.Load(source);
                var image = ImageDecoder.ToBgra32(bitmap);
                return _engine.Recognize(image, cancellationToken);
            }, cancellationToken).ConfigureAwait(false);
            if (!cancellationToken.IsCancellationRequested) Post(() => { if (ReferenceEquals(_cts, cts)) ApplyDocument(document); });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.Error("文字识别失败。", ex);
            if (!cancellationToken.IsCancellationRequested) Post(() => { if (ReferenceEquals(_cts, cts)) ApplyError(ex); });
        }
    }

    private void Post(Action action) => _context.Dispatcher.Post(() => { if (!_disposed) action(); });

    private void ApplyDocument(OcrDocument document)
    {
        _document = document;
        if (!document.HasText) ShowState(Strings.view_ocr_panel_layout_no_text_recognized.CurrentValue, Strings.view_ocr_panel_layout_no_text_was_recognized.CurrentValue, Strings.view_ocr_panel_layout_try_accurate_model_clearer_image.CurrentValue, StatusKind.Warning);
        else
        {
            _progressVisible = false; _outputVisible = true; _modelPickerEnabled = true; _original = document.Text;
            RestoreOriginal(); SetStatus(Strings.view_ocr_panel_layout_recognition_complete.CurrentValue, StatusKind.Success); SetActionsEnabled(true);
        }
        _elapsed = $"·  {document.Elapsed.TotalMilliseconds:F0} ms";
        RequestRender();
    }

    private void ApplyError(Exception error)
    {
        _document = null;
        ShowState(Strings.view_ocr_panel_layout_recognition_failed.CurrentValue, Strings.view_ocr_panel_layout_could_not_recognize_image.CurrentValue, OcrErrorText.Hint(error), StatusKind.Error);
    }

    internal void RestoreOriginal()
    {
        _merge = false; _mergeSnapshot = null; _outputText = _original; _selectedLine = -1;
        UpdateEditor();
        RequestRender();
    }

    private void OnOutputInput(InputEvent e) { _outputText = e.Value; UpdateEditor(); }
    internal void SetOutputTextForTest(string text) { _outputText = text ?? string.Empty; UpdateEditor(); RequestRender(); }

    private void UpdateEditor()
    {
        if (_document is not { HasText: true }) return;
        var normalized = _outputText.ReplaceLineEndings("\n");
        var lines = normalized.Length == 0 ? 0 : 1 + normalized.Count(c => c == '\n');
        _countText = string.Format(Strings.view_ocr_panel_layout_lines_characters.CurrentValue, lines, normalized.Length - Math.Max(0, lines - 1));
        var unchanged = normalized == _original && !_merge;
        _restoreVisible = !unchanged;
        if (!unchanged) _selectedLine = -1;
        RequestRender();
    }

    private void SelectLine(int index)
    {
        if (_document is null || _merge || index < 0 || index >= _document.Lines.Count) return;
        var text = _outputText.ReplaceLineEndings("\n");
        if (text != _original) return;
        var start = 0;
        for (var i = 0; i < index; i++) start = text.IndexOf('\n', start) + 1;
        var end = start + _document.Lines[index].Text.Length;
        _selectedLine = index;
        if (_outputRef.Current is InputElement input) { try { input.Focus(); input.SetSelectionRange(start, end); } catch { } }
        RequestRender();
    }

    private void OnMergeChanged(bool value)
    {
        if (_document is not { HasText: true }) return;
        _merge = value;
        if (_merge)
        {
            var current = _outputText.ReplaceLineEndings("\n");
            var merged = TextMerger.Merge(current.Split('\n'));
            _mergeSnapshot = (current, merged); _outputText = merged;
        }
        else
        {
            if (_mergeSnapshot is { } snapshot && _outputText == snapshot.Merged) _outputText = snapshot.Lines;
            _mergeSnapshot = null;
        }
        UpdateEditor(); RequestRender();
    }

    private void Copy() { var t = CurrentText(); if (t.Length == 0) ShowActionWarning(Strings.view_ocr_panel_layout_no_text_copy_yet.CurrentValue); else _context.Close(new CommandAction.CopyText(t)); }
    private void Paste() { var t = CurrentText(); if (t.Length == 0) ShowActionWarning(Strings.view_ocr_panel_layout_no_text_paste_yet.CurrentValue); else _context.Close(new CommandAction.PasteText(t)); }
    private string CurrentText() => _outputText.Trim();

    private void OnCopyClick(PointerEvent e) => Copy();
    private void OnPasteClick(PointerEvent e) => Paste();
    private void OnCloseClick(PointerEvent e) => _context.Close(new CommandAction.KeepOpen(null));
    private void OnRestoreClick(PointerEvent e) => RestoreOriginal();
    private void OnRetryClipboardClick(PointerEvent e) => _ = ReadClipboardAsync();
    private void OnCancelModelSwitchClick(PointerEvent e) => SetPendingModel(null);
    private void OnConfirmModelSwitchClick(PointerEvent e) { if (_pendingModel.Length > 0) SelectModel(_pendingModel, confirmed: true); }
    private void OnModelCancelClick(PointerEvent e) => _modelDialog.Cancel();
    private void OnModelConfirmClick(PointerEvent e) => _modelDialog.Confirm();
    private void OnModelDialogKeyDown(KeyEvent e) { if (e.Key == "Escape") { e.PreventDefault(); e.StopPropagation(); _modelDialog.Cancel(); } }

    private void OnRootKeyDown(KeyEvent e)
    {
        if (e.Key != "Escape") return;
        e.PreventDefault();
        if (_modelDialog.Visible) _modelDialog.Cancel(); else _context.Close(new CommandAction.KeepOpen(null));
    }

    internal void SelectModel(string id, bool confirmed = false)
    {
        if (_disposed) return;
        SetPendingModel(null);
        if (id == _engine.CurrentModel.Id) return;
        if (!confirmed && _document is { HasText: true } && HasEdits())
        {
            SetPendingModel(id);
            return;
        }
        _modelDialog.Request(OcrEngine.ResolveModel(id));
        RequestRender();
    }

    private void SetPendingModel(string? id)
    {
        _pendingModel = id ?? string.Empty;
        _switchPrompt = id is null ? string.Empty : string.Format(Strings.view_ocr_panel_layout_switching_will_overwrite_edits.CurrentValue, OcrEngine.ResolveModel(id).Summary);
        RequestRender();
    }

    private bool _confirmSwitchVisible => _pendingModel.Length > 0;
    private string _modelPickerClass => _modelPickerEnabled ? "ocr-model-picker" : "ocr-model-picker is-disabled";

    private bool HasEdits()
    {
        var current = _outputText;
        if (_mergeSnapshot is { } snapshot && current == snapshot.Merged) current = snapshot.Lines;
        return current.ReplaceLineEndings("\n") != _original;
    }

    private void Zoom(double factor) { _zoomScale = Math.Clamp(_zoomScale * factor, 0.1, 8); UpdateZoom(); }
    private void ActualSize() { _zoomScale = 1; UpdateZoom(); }
    private void FitImage() { _zoomScale = 1; UpdateZoom(); }
    private void UpdateZoom()
    {
        _zoomLabel = _zoomScale < 0.1 ? _zoomScale.ToString("P1") : _zoomScale.ToString("P0");
        _zoomInEnabled = _hasImage && _zoomScale < 8; _zoomOutEnabled = _hasImage && _zoomScale > 0.1;
        RequestRender();
    }

    private void OnZoomOutClick(PointerEvent e) => Zoom(0.8);
    private void OnZoomInClick(PointerEvent e) => Zoom(1.25);
    private void OnActualSizeClick(PointerEvent e) => ActualSize();
    private void OnFitClick(PointerEvent e) => FitImage();

    private void OnDrawPreview(DrawingSurfacePaintContext context)
    {
        if (_previewBitmap is null || !_hasImage) return;
        var b = context.ContentBox;
        var scale = Math.Min(b.Width / _imageWidth, b.Height / _imageHeight) * _zoomScale;
        var dw = _imageWidth * scale; var dh = _imageHeight * scale;
        var dx = b.X + (b.Width - dw) / 2; var dy = b.Y + (b.Height - dh) / 2;
        context.DrawingContext.DrawImage(_previewBitmap, new AwAUI.Rect((float)dx, (float)dy, (float)dw, (float)dh), ImageSampling.Linear, 1f);
        if (_selectedLine >= 0 && !_merge && _document is { } doc && _selectedLine < doc.Lines.Count)
        {
            var line = doc.Lines[_selectedLine];
            context.DrawingContext.StrokeRect(new AwAUI.Rect((float)(dx + line.Left * scale), (float)(dy + line.Top * scale), (float)(line.Width * scale), (float)(line.Height * scale)), AwAUI.Color.FromRgb(0, 120, 255), new Stroke(2));
        }
    }

    private void OnPreviewPointerDown(PointerEvent e)
    {
        if (_document is null || _merge || _imageWidth <= 0) return;
        if (e.CurrentTarget is not Element target) return;
        var rect = target.BoundingRect;
        var scale = Math.Min(rect.Width / _imageWidth, rect.Height / _imageHeight) * _zoomScale;
        var imageTop = rect.Y + (rect.Height - (_imageHeight * scale)) / 2;
        var y = (e.Position.Y - imageTop) / scale;
        var best = 0; var bestDist = double.MaxValue;
        for (var i = 0; i < _document.Lines.Count; i++)
        {
            var d = Math.Abs(_document.Lines[i].CenterY - y);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        SelectLine(best);
    }

    private void RequestRender() { if (!_disposed) RefreshRequested?.Invoke(); }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        _modelDialog.Dispose();
        _cts?.Cancel(); _cts?.Dispose();
        _previewBitmap?.Dispose(); _previewBitmap = null;
        _systemBitmap?.Dispose(); _systemBitmap = null;
        _document = null; RefreshRequested = null;
    }
}
