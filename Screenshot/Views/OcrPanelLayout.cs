using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using XTools.Contracts;
using Screenshot.Localization;
using Screenshot.Ocr;

namespace Screenshot.Views;

/// <summary>启动器和截图窗口共用的原图对照编辑器；控件结构定义在 OcrPanelLayout.axaml。</summary>
internal sealed partial class OcrPanelLayout : UserControl, ILayout
{
    private readonly ILayoutContext _context;
    private readonly OcrEngine _engine;
    private readonly IPluginLogger _log;
    private readonly OcrPalette _palette = new();
    private readonly Grid _root;
    private readonly OcrPreview _preview;
    private readonly TextBlock _sourceName;
    private readonly TextBlock _dimensions;
    private readonly TextBlock _statusChipText;
    private readonly TextBlock _statusIcon;
    private readonly TextBlock _elapsed;
    private readonly TextBlock _countText;
    private readonly TextBlock _emptyTitle;
    private readonly TextBlock _emptyHint;
    private readonly TextBlock _emptyIcon;
    private readonly StackPanel _emptyState;
    private readonly ProgressBar _progress;
    private readonly TextBox _output;
    private readonly ToggleButton _mergeToggle;
    private readonly Button _copyButton;
    private readonly Button _pasteButton;
    private readonly Button _restoreButton;
    private readonly Button _retryButton;
    private readonly StackPanel _zoomTools;
    private readonly Button[] _models;
    private readonly StackPanel _modelPicker;
    private readonly Grid _actions;
    private readonly Grid _confirmSwitch;
    private readonly TextBlock _switchPrompt;
    private readonly TextBlock _imagePlaceholder;
    private string? _pendingModel;

    private Bitmap? _bitmap;
    private CancellationTokenSource? _cts;
    private OcrSource? _source;
    private OcrDocument? _document;
    private (string Lines, string Merged)? _mergeSnapshot;
    private string _original = string.Empty;
    private bool _disposed;

    public Control Root => this;
    public string? SearchBoxPlaceholder => null;

    public OcrPanelLayout(ILayoutContext context, OcrEngine engine, OcrSource? source)
    {
        InitializeComponent();
        _context = context;
        _engine = engine;
        _log = context.Plugin.Log;
        _root = RootGrid;
        _statusIcon = StatusIcon;
        _statusChipText = StatusChipText;
        _elapsed = ElapsedText;
        _sourceName = SourceNameText;
        _dimensions = DimensionsText;
        _countText = CountText;
        _output = OutputBox;
        foreach (var suffix in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            _output.Resources["TextControlBackground" + suffix] = Brushes.Transparent;
            _output.Resources["TextControlBorderBrush" + suffix] = Brushes.Transparent;
        }
        _mergeToggle = MergeToggle;
        _copyButton = CopyButton;
        _pasteButton = PasteButton;
        _restoreButton = RestoreButton;
        _retryButton = RetryButton;
        _zoomTools = ZoomToolsPanel;
        _modelPicker = ModelPickerPanel;
        _actions = ActionsPanel;
        _confirmSwitch = ConfirmSwitch;
        _switchPrompt = SwitchPromptText;
        _imagePlaceholder = ImagePlaceholder;
        _emptyIcon = EmptyIcon;
        _emptyTitle = EmptyTitleText;
        _emptyHint = EmptyHintText;
        _emptyState = EmptyState;
        _progress = EmptyProgressBar;

        _models = [TinyModelButton, SmallModelButton, MediumModelButton];
        for (var i = 0; i < _models.Length; i++)
        {
            var button = _models[i];
            var tip = string.Format(
                Strings.view_ocr_panel_layout_re_recognize_after_switching.CurrentValue,
                OcrEngine.Models[i].Name);
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, OcrEngine.Models[i].Summary);
        }

        _sourceName.Text = source?.DisplayName ?? Strings.ocr_source_clipboard_image.CurrentValue;
        _preview = new OcrPreview(_palette);
        PreviewHost.Content = _preview.Root;
        _preview.LineClicked += SelectLine;
        _preview.ScaleChanged += UpdateZoomControls;
        _output.TextChanged += OnTextChanged;
        ModelDialog.Attach(engine, PanelContent, ModelNotice, UpdateModelPicker, () =>
        {
            if (_source is { } current) BeginRecognition(current);
        });

        SetActionsEnabled(false);

        if (source is null)
        {
            ShowState(
                Strings.view_ocr_panel_layout_reading.CurrentValue,
                Strings.view_ocr_panel_layout_reading_clipboard.CurrentValue,
                string.Empty,
                StatusKind.Working);
            _root.AttachedToVisualTree += OnAttachedToVisualTree;
        }
        else
        {
            ShowPreview(source);
            BeginRecognition(source);
        }
    }

    private void UpdateZoomControls(double scale)
    {
        ZoomActualButton.Content = scale < 0.1 ? scale.ToString("P1") : scale.ToString("P0");
        ZoomInButton.IsEnabled = _preview.CanZoomIn;
        ZoomOutButton.IsEnabled = _preview.CanZoomOut;
    }

    private void OnModelButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            ChangeModel(id);
        }
    }

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => _preview.Zoom(0.8);

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => _preview.Zoom(1.25);

    private void OnActualSizeClick(object? sender, RoutedEventArgs e) => _preview.ActualSize();

    private void OnFitClick(object? sender, RoutedEventArgs e) => _preview.Fit();

    private void OnRestoreClick(object? sender, RoutedEventArgs e) => RestoreOriginal();

    private void OnRetryClipboardClick(object? sender, RoutedEventArgs e) => _ = ReadClipboardAsync();

    private void OnCancelModelSwitchClick(object? sender, RoutedEventArgs e) => SetPendingModel(null);

    private void OnConfirmModelSwitchClick(object? sender, RoutedEventArgs e)
    {
        if (_pendingModel is { } id)
        {
            ChangeModel(id, confirmed: true);
        }
    }

    private void UpdateModelPicker()
    {
        for (var i = 0; i < _models.Length; i++)
        {
            var selected = OcrEngine.Models[i].Id == _engine.CurrentModel.Id;
            var button = _models[i];
            button.Background = selected ? _palette.AccentSoft : Brushes.Transparent;
            button.Foreground = selected ? _palette.AccentText : _palette.SecondaryText;
            button.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
            AutomationProperties.SetName(button, OcrEngine.Models[i].Summary + (selected ? Strings.view_ocr_panel_layout_selected.CurrentValue : ""));
        }
    }

    private void SetPendingModel(string? id)
    {
        _pendingModel = id;
        _actions.IsVisible = id is null;
        _confirmSwitch.IsVisible = id is not null;
        if (id is not null)
            _switchPrompt.Text = string.Format(Strings.view_ocr_panel_layout_switching_will_overwrite_edits.CurrentValue, OcrEngine.ResolveModel(id).Summary);
    }

    private void ChangeModel(string id, bool confirmed = false)
    {
        if (_disposed) return;
        SetPendingModel(null);
        if (id == _engine.CurrentModel.Id) return;
        if (!confirmed && _document is { HasText: true } && HasEdits())
        {
            SetPendingModel(id);
            return;
        }

        ModelDialog.Request(OcrEngine.ResolveModel(id));
    }

    private bool HasEdits()
    {
        var current = _output.Text ?? "";
        if (_mergeSnapshot is { } snapshot && current == snapshot.Merged) current = snapshot.Lines;
        return current.ReplaceLineEndings("\n") != _original;
    }

    private enum StatusKind { Working, Success, Warning, Error }

    private void SetStatus(string message, StatusKind kind)
    {
        (_statusIcon.Text, _statusIcon.Foreground) = kind switch
        {
            StatusKind.Success => ("\uE73E", _palette.Success),
            StatusKind.Error => ("\uE783", _palette.Error),
            StatusKind.Warning => ("\uE7BA", _palette.Warning),
            _ => ("\uE916", _palette.Accent),
        };
        _statusChipText.Text = message;
    }

    internal void ShowActionWarning(string message)
    {
        _elapsed.Text = "";
        SetStatus(message, StatusKind.Warning);
    }

    private void ShowState(string status, string title, string hint, StatusKind kind)
    {
        var busy = kind == StatusKind.Working;
        _elapsed.Text = _countText.Text = "";
        _emptyTitle.Text = title;
        _emptyHint.Text = hint;
        _emptyHint.IsVisible = hint.Length > 0;
        _emptyIcon.Text = kind == StatusKind.Error ? "\uE783" : "\uEB9F";
        _emptyIcon.IsVisible = !busy;
        _progress.IsVisible = _progress.IsIndeterminate = busy;
        _retryButton.IsVisible = !busy && _source is null;
        _emptyState.IsVisible = true;
        _output.IsVisible = false;
        _restoreButton.IsVisible = false;
        _modelPicker.IsEnabled = !busy;
        SetActionsEnabled(false);
        SetStatus(status, kind);
    }

    private void SetActionsEnabled(bool enabled)
    {
        _mergeToggle.IsEnabled = _copyButton.IsEnabled = _pasteButton.IsEnabled = enabled;
        _mergeToggle.Opacity = enabled ? 1 : 0.45;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _root.AttachedToVisualTree -= OnAttachedToVisualTree;
        _ = ReadClipboardAsync();
    }

    private async Task ReadClipboardAsync()
    {
        ShowState(Strings.view_ocr_panel_layout_reading.CurrentValue, Strings.view_ocr_panel_layout_reading_clipboard.CurrentValue, "", StatusKind.Working);
        try
        {
            var clipboard = TopLevel.GetTopLevel(_root)?.Clipboard;
            using var bitmap = clipboard is null ? null : await clipboard.TryGetBitmapAsync();
            if (_disposed) return;
            if (bitmap is not null)
            {
                using var stream = new MemoryStream();
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                var source = OcrSource.FromBytes(stream.ToArray(), Strings.ocr_source_clipboard_image.CurrentValue);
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

    private void ShowPreview(OcrSource source)
    {
        _sourceName.Text = source.DisplayName;
        ToolTip.SetTip(_sourceName, source.DisplayName);
        try
        {
            using var stream = new MemoryStream(source.ReadAllBytes(), writable: false);
            _bitmap = new Bitmap(stream);
            _preview.SetImage(_bitmap);
            _imagePlaceholder.IsVisible = false;
            ZoomToolsPanel.IsEnabled = true;
            _dimensions.Text = $"{_bitmap.PixelSize.Width} × {_bitmap.PixelSize.Height} px";
        }
        catch (Exception ex)
        {
            _log.Warn($"图片预览失败：{ex.Message}");
        }
    }

    private void BeginRecognition(OcrSource source)
    {
        _source = source;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(_context.CancellationToken);
        _document = null;
        _preview.SetLines([]);
        _mergeSnapshot = null;
        _mergeToggle.IsChecked = false;
        ShowState(Strings.view_ocr_panel_layout_recognizing.CurrentValue, Strings.view_ocr_panel_layout_extracting_text.CurrentValue, _engine.CurrentModel.Name + Strings.view_ocr_panel_layout_local_recognition.CurrentValue, StatusKind.Working);
        _ = RecognizeAsync(source, _cts);
    }

    private async Task RecognizeAsync(OcrSource source, CancellationTokenSource cts)
    {
        var cancellationToken = cts.Token;
        try
        {
            var document = await Task.Run(
                () =>
                {
                    using var bitmap = ImageDecoder.Load(source);
                    var image = ImageDecoder.ToBgra32(bitmap);
                    return _engine.Recognize(image, cancellationToken);
                },
                cancellationToken).ConfigureAwait(false);

            if (!cancellationToken.IsCancellationRequested)
            {
                Post(() =>
                {
                    if (ReferenceEquals(_cts, cts))
                    {
                        ApplyDocument(document);
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // 布局已结束、切换了模型或插件正在卸载，旧结果不再需要。
        }
        catch (Exception ex)
        {
            _log.Error("文字识别失败。", ex);
            if (!cancellationToken.IsCancellationRequested)
            {
                Post(() =>
                {
                    if (ReferenceEquals(_cts, cts))
                    {
                        ApplyError(ex);
                    }
                });
            }
        }
    }

    private void Post(Action action) => _context.Dispatcher.Post(() =>
    {
        if (!_disposed) action();
    });

    private void ApplyDocument(OcrDocument document)
    {
        _document = document;
        if (!document.HasText)
        {
            ShowState(Strings.view_ocr_panel_layout_no_text_recognized.CurrentValue, Strings.view_ocr_panel_layout_no_text_was_recognized.CurrentValue, Strings.view_ocr_panel_layout_try_accurate_model_clearer_image.CurrentValue, StatusKind.Warning);
        }
        else
        {
            _progress.IsIndeterminate = false;
            _emptyState.IsVisible = false;
            _output.IsVisible = true;
            _modelPicker.IsEnabled = true;
            _original = document.Text;
            RestoreOriginal();
            SetStatus(Strings.view_ocr_panel_layout_recognition_complete.CurrentValue, StatusKind.Success);
            SetActionsEnabled(true);
        }

        _elapsed.Text = $"·  {document.Elapsed.TotalMilliseconds:F0} ms";
    }

    private void ApplyError(Exception error)
    {
        _document = null;
        ShowState(Strings.view_ocr_panel_layout_recognition_failed.CurrentValue, Strings.view_ocr_panel_layout_could_not_recognize_image.CurrentValue, OcrErrorText.Hint(error), StatusKind.Error);
    }

    private void RestoreOriginal()
    {
        _mergeToggle.IsChecked = false;
        _mergeSnapshot = null;
        _output.Text = _original;
        _output.CaretIndex = 0;
        UpdateEditor();
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e) => UpdateEditor();

    private void UpdateEditor()
    {
        if (_document is not { HasText: true } document) return;
        var text = _output.Text ?? "";
        var normalized = text.ReplaceLineEndings("\n");
        var lines = normalized.Length == 0 ? 0 : 1 + normalized.Count(c => c == '\n');
        _countText.Text = string.Format(Strings.view_ocr_panel_layout_lines_characters.CurrentValue, lines, normalized.Length - Math.Max(0, lines - 1));
        var unchanged = normalized == _original && _mergeToggle.IsChecked != true;
        _restoreButton.IsVisible = !unchanged;
        // 文本编辑后，识别引擎返回的行号与字符位置可能不再对应。
        _preview.SetLines(unchanged ? document.Lines : []);
    }

    private void SelectLine(int index)
    {
        if (_document is null || _mergeToggle.IsChecked == true) return;
        var text = _output.Text ?? "";
        if (text.ReplaceLineEndings("\n") != _original) return;
        var start = 0;
        for (var i = 0; i < index; i++)
            start = text.IndexOf('\n', start) + 1;
        var end = start + _document.Lines[index].Text.Length;
        _output.Focus();
        _output.CaretIndex = end;
        _output.SelectionStart = start;
        _output.SelectionEnd = end;
    }

    private void OnMergeClick(object? sender, RoutedEventArgs e)
    {
        if (_document is not { HasText: true })
        {
            return;
        }

        var current = _output.Text ?? string.Empty;
        if (_mergeToggle.IsChecked == true)
        {
            var merged = TextMerger.Merge(current.ReplaceLineEndings("\n").Split('\n'));
            _mergeSnapshot = (current, merged);
            _output.Text = merged;
        }
        else
        {
            // 只有合并后未再编辑，才能安全地还原原来的换行和空白。
            // Never replace edits made in the single-line view with an older draft.
            if (_mergeSnapshot is { } snapshot && current == snapshot.Merged)
            {
                _output.Text = snapshot.Lines;
            }

            _mergeSnapshot = null;
        }

        UpdateEditor();
    }

    private void OnCopy(object? sender, RoutedEventArgs e)
    {
        var text = CurrentText();
        if (text.Length == 0) ShowActionWarning(Strings.view_ocr_panel_layout_no_text_copy_yet.CurrentValue);
        else _context.Close(new CommandAction.CopyText(text));
    }

    private void OnPaste(object? sender, RoutedEventArgs e)
    {
        var text = CurrentText();
        if (text.Length == 0) ShowActionWarning(Strings.view_ocr_panel_layout_no_text_paste_yet.CurrentValue);
        else _context.Close(new CommandAction.PasteText(text));
    }

    private void OnClose(object? sender, RoutedEventArgs e) =>
        _context.Close(new CommandAction.KeepOpen(null));

    private string CurrentText() => _output.Text?.Trim() ?? string.Empty;

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        ModelDialog.Dispose();
        _root.AttachedToVisualTree -= OnAttachedToVisualTree;
        _output.TextChanged -= OnTextChanged;
        _preview.LineClicked -= SelectLine;
        _preview.ScaleChanged -= UpdateZoomControls;
        _progress.IsIndeterminate = false;
        _cts?.Cancel();
        _cts?.Dispose();
        _preview.Dispose();
        _bitmap?.Dispose();
        _bitmap = null;
        _source = null;
        _document = null;
        _mergeSnapshot = null;
        _root.Children.Clear();
        return ValueTask.CompletedTask;
    }
}
