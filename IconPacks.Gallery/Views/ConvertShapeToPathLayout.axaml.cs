using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using IconPacks.Gallery.Localization;
using IconPacks.Gallery.Services;
using XTools.Contracts;

namespace IconPacks.Gallery.Views;

/// <summary>
/// convertShapetoPath 面板：左侧渲染原始 SVG，右侧按原 viewBox 渲染 svg_union 生成的 PathData。
/// 自动加载启动器传入的第一个有效 SVG 文件。
/// 下方复用 IconPacks.Gallery 的数据框与悬停复制样式，仅提供 PathData 格式。
/// </summary>
internal sealed partial class ConvertShapeToPathLayout : UserControl, ILayout
{
    private readonly ILayoutContext _context;
    private readonly IPluginContext _pluginContext;
    private readonly SvgUnionConverter _converter;
    private readonly CancellationTokenSource _layoutCts;
    private readonly DispatcherTimer _statusTimer;
    private readonly IBrush? _defaultStatusBrush;

    private Bitmap? _originalBitmap;
    private string _pathData = string.Empty;
    private string? _sourceFilePath;
    private string? _lastErrorMessage;
    private int _loadVersion;
    private bool _isConverting;
    private bool _disposed;
    private Task _pendingLoadTask = Task.CompletedTask;

    public ConvertShapeToPathLayout(
        ILayoutContext context,
        IPluginContext pluginContext,
        SvgUnionConverter converter,
        string? initialSvgPath = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _pluginContext = pluginContext ?? throw new ArgumentNullException(nameof(pluginContext));
        _converter = converter ?? throw new ArgumentNullException(nameof(converter));
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        InitializeComponent();
        _defaultStatusBrush = StatusBadgeText.Foreground;

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread)
        {
            Interval = TimeSpan.FromSeconds(1.8),
        };
        _statusTimer.Tick += OnStatusTimerTick;

        ToolTip.SetTip(CopyDataButton, Strings.convert_copy_hint.CurrentValue);
        DataPreviewBox.SizeChanged += OnDataPreviewSizeChanged;
        RootBorder.AddHandler(InputElement.KeyDownEvent, OnRootKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        AttachedToVisualTree += OnRootAttachedToVisualTree;

        if (!string.IsNullOrWhiteSpace(initialSvgPath))
        {
            _pendingLoadTask = LoadCoreAsync(initialSvgPath);
        }
        else
        {
            ShowEmptyState();
        }
    }

    public Control Root => this;

    public string? SearchBoxPlaceholder => null;

    internal string PathDataValue => _pathData;
    internal string? SourceFilePath => _sourceFilePath;
    internal string? LastErrorMessage => _lastErrorMessage;
    internal bool IsConverting => _isConverting;
    internal Task PendingLoadTask => _pendingLoadTask;
    internal Func<string, Task>? WriteClipboardOverride { get; set; }

    internal Image OriginalSvgControl => OriginalSvgImage;
    internal Bitmap? OriginalBitmap => _originalBitmap;
    internal PathDataPreviewControl ConvertedPreviewControl => ConvertedPathPreview;
    internal Button CopyButtonControl => CopyDataButton;
    internal TextBlock DataPreviewControl => DataPreviewText;
    internal Border DataPreviewBoxControl => DataPreviewBox;
    internal Border DataPreviewBoxPanel => DataPreviewBox;
    internal Border CopyToastControl => CopyToast;
    internal TextBlock StatusTextControl => CopyStatusText;
    internal string StatusTextValue => CopyStatusText.Text ?? string.Empty;
    internal TextBlock OriginalPlaceholderControl => OriginalPlaceholderText;
    internal TextBlock PathPlaceholderControl => PathPlaceholderText;

    internal Task LoadSvgFileAsync(string? svgFilePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pendingLoadTask = LoadCoreAsync(svgFilePath);
        return _pendingLoadTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _loadVersion++;
        _statusTimer.Stop();
        _statusTimer.Tick -= OnStatusTimerTick;
        DataPreviewBox.SizeChanged -= OnDataPreviewSizeChanged;
        RootBorder.RemoveHandler(InputElement.KeyDownEvent, OnRootKeyDown);
        AttachedToVisualTree -= OnRootAttachedToVisualTree;

        ClearOriginalBitmap();
        ConvertedPathPreview.PathGeometry = null;
        ConvertedPathPreview.ViewBox = null;
        _pathData = string.Empty;

        try
        {
            _layoutCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _layoutCts.Dispose();
        return ValueTask.CompletedTask;
    }

    private void OnDataPreviewSizeChanged(object? sender, EventArgs e) =>
        UpdateDataPreviewText();

    private async Task LoadCoreAsync(string? svgFilePath)
    {
        if (_disposed)
        {
            return;
        }

        var version = ++_loadVersion;
        if (string.IsNullOrWhiteSpace(svgFilePath))
        {
            ShowEmptyState();
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(svgFilePath.Trim());
        }
        catch (Exception ex)
        {
            ShowInputError(svgFilePath, Strings.convert_invalid_svg.CurrentValue, ex.Message);
            return;
        }

        if (!SvgUnionConverter.IsSvgFile(fullPath))
        {
            ShowInputError(fullPath, Strings.convert_invalid_svg.CurrentValue, null);
            return;
        }

        if (!File.Exists(fullPath))
        {
            ShowInputError(fullPath, Strings.convert_file_missing.CurrentValue, null);
            return;
        }

        _sourceFilePath = fullPath;
        _isConverting = true;
        _lastErrorMessage = null;
        ClearResultForLoad();

        OriginalFileNameText.Text = Path.GetFileName(fullPath);
        ToolTip.SetTip(OriginalFileNameText, fullPath);
        ToolTip.SetTip(OriginalStageBorder, fullPath);
        OriginalPlaceholderText.Text = Strings.convert_status_rendering.CurrentValue;
        OriginalPlaceholderText.IsVisible = true;
        PathPlaceholderText.Text = Strings.convert_status_converting.CurrentValue;
        PathPlaceholderText.IsVisible = true;
        SetStatusText(Strings.convert_status_converting.CurrentValue, isError: false);

        // svg_union 原生转换与 Svg.Skia 原图渲染相互独立，并行执行且都不阻塞 UI 线程。
        var nativeTask = Task.Run(() => _converter.ConvertWithViewBox(fullPath), CancellationToken.None);
        var previewTask = Task.Run(
            () => SvgPreviewRenderer.RenderPng(fullPath, 512),
            CancellationToken.None);

        string? convertedPath = null;
        SvgViewBox? viewBox = null;
        Exception? convertError = null;
        try
        {
            (convertedPath, viewBox) = await nativeTask;
        }
        catch (Exception ex)
        {
            convertError = ex;
        }

        if (_disposed || version != _loadVersion)
        {
            return;
        }

        if (convertError is not null)
        {
            ShowConversionError(convertError, fullPath);
        }
        else if (!ApplyPathData(convertedPath!, viewBox))
        {
            ShowConversionError(new InvalidDataException("Generated path data could not be parsed."), fullPath);
        }

        byte[]? previewResult;
        try
        {
            previewResult = await previewTask;
        }
        catch (Exception ex)
        {
            previewResult = null;
            _pluginContext.Log.Warn($"原始 SVG 预览渲染失败：{ex.GetType().Name}");
        }

        if (_disposed || version != _loadVersion)
        {
            return;
        }

        ApplyOriginalPreview(previewResult);
        _isConverting = false;
    }

    private bool ApplyPathData(string pathData, SvgViewBox? viewBox)
    {
        try
        {
            var geometry = Geometry.Parse(pathData);
            _pathData = pathData;
            ConvertedPathPreview.PathGeometry = geometry;
            ConvertedPathPreview.ViewBox = viewBox;
            ConvertedPathPreview.IsVisible = true;
            PathPlaceholderText.IsVisible = false;

            PathLengthText.Text = string.Format(CultureInfo.CurrentCulture, Strings.convert_path_length_format.CurrentValue, pathData.Length);
            CopyDataButton.IsEnabled = true;
            UpdateDataPreviewText();
            SetStatusText(string.Format(CultureInfo.CurrentCulture, Strings.convert_status_ready_format.CurrentValue, pathData.Length), isError: false);
            return true;
        }
        catch (Exception)
        {
            _pathData = string.Empty;
            ConvertedPathPreview.PathGeometry = null;
            ConvertedPathPreview.ViewBox = null;
            CopyDataButton.IsEnabled = false;
            UpdateDataPreviewText();
            return false;
        }
    }

    private void ApplyOriginalPreview(byte[]? png)
    {
        ClearOriginalBitmap();
        if (png is { Length: > 0 })
        {
            try
            {
                using var stream = new MemoryStream(png, writable: false);
                var bitmap = new Bitmap(stream);
                _originalBitmap = bitmap;
                OriginalSvgImage.Source = bitmap;
                OriginalSvgImage.IsVisible = true;
                OriginalPlaceholderText.IsVisible = false;
                return;
            }
            catch (Exception ex)
            {
                _pluginContext.Log.Warn($"原始 SVG 位图解码失败：{ex.GetType().Name}");
            }
        }

        OriginalSvgImage.IsVisible = false;
        OriginalPlaceholderText.Text = Strings.convert_preview_failed.CurrentValue;
        OriginalPlaceholderText.IsVisible = true;
    }

    private void ShowConversionError(Exception error, string fullPath)
    {
        _isConverting = false;
        _lastErrorMessage = DescribeError(error);
        _pathData = string.Empty;
        ConvertedPathPreview.PathGeometry = null;
        ConvertedPathPreview.ViewBox = null;
        ConvertedPathPreview.IsVisible = true;
        PathPlaceholderText.Text = _lastErrorMessage;
        PathPlaceholderText.IsVisible = true;
        CopyDataButton.IsEnabled = false;
        PathLengthText.Text = "0";
        UpdateDataPreviewText();
        SetStatusText(_lastErrorMessage, isError: true);
        ToolTip.SetTip(StatusBadgeText, error.Message);
        _pluginContext.Log.Warn($"SVG 转 PathData 失败（{error.GetType().Name}）：{Path.GetFileName(fullPath)}");
    }

    private void ShowInputError(string path, string message, string? detail)
    {
        _sourceFilePath = null;
        _isConverting = false;
        _lastErrorMessage = message;
        ClearResultForLoad();
        OriginalFileNameText.Text = Path.GetFileName(path.Trim());
        ToolTip.SetTip(OriginalFileNameText, path);
        OriginalPlaceholderText.Text = message;
        OriginalPlaceholderText.IsVisible = true;
        PathPlaceholderText.Text = message;
        PathPlaceholderText.IsVisible = true;
        SetStatusText(message, isError: true);
        ToolTip.SetTip(StatusBadgeText, detail ?? message);
    }

    private void ShowEmptyState()
    {
        _sourceFilePath = null;
        _isConverting = false;
        _lastErrorMessage = null;
        ClearResultForLoad();
        OriginalFileNameText.Text = string.Empty;
        ToolTip.SetTip(OriginalFileNameText, null);
        ToolTip.SetTip(OriginalStageBorder, null);
        ToolTip.SetTip(StatusBadgeText, null);
        OriginalPlaceholderText.Text = Strings.convert_empty_hint.CurrentValue;
        OriginalPlaceholderText.IsVisible = true;
        PathPlaceholderText.Text = Strings.convert_empty_path_hint.CurrentValue;
        PathPlaceholderText.IsVisible = true;
        SetStatusText(Strings.convert_empty_title.CurrentValue, isError: false);
    }

    private void ClearResultForLoad()
    {
        _pathData = string.Empty;
        ClearOriginalBitmap();
        OriginalSvgImage.Source = null;
        OriginalSvgImage.IsVisible = false;
        ConvertedPathPreview.PathGeometry = null;
        ConvertedPathPreview.ViewBox = null;
        CopyDataButton.IsEnabled = false;
        PathLengthText.Text = "0";
        CopyStatusText.Text = string.Empty;
        CopyToast.IsVisible = false;
        _statusTimer.Stop();
        UpdateDataPreviewText();
    }

    private void ClearOriginalBitmap()
    {
        OriginalSvgImage.Source = null;
        _originalBitmap?.Dispose();
        _originalBitmap = null;
    }

    private void SetStatusText(string text, bool isError)
    {
        StatusBadgeText.Text = text;
        StatusBadgeText.Foreground = isError
            ? new SolidColorBrush(Color.Parse("#D13438"))
            : _defaultStatusBrush;
        if (!isError)
        {
            ToolTip.SetTip(StatusBadgeText, text);
        }
    }

    private static string DescribeError(Exception error) => error switch
    {
        DllNotFoundException or EntryPointNotFoundException or BadImageFormatException =>
            Strings.convert_native_missing.CurrentValue,
        SvgUnionException { ErrorCode: 2 } => Strings.convert_error_io.CurrentValue,
        SvgUnionException { ErrorCode: 3 } => Strings.convert_error_parse.CurrentValue,
        SvgUnionException { ErrorCode: 4 } => Strings.convert_error_no_geometry.CurrentValue,
        SvgUnionException { ErrorCode: 5 } => Strings.convert_error_unsupported.CurrentValue,
        SvgUnionException ex => string.Format(CultureInfo.CurrentCulture, Strings.convert_failed_format.CurrentValue, ex.NativeMessage),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.convert_failed_format.CurrentValue, error.Message),
    };

    private void UpdateDataPreviewText()
    {
        if (_pathData.Length == 0)
        {
            DataPreviewText.Text = string.Empty;
            ToolTip.SetTip(DataPreviewText, null);
            return;
        }

        var height = DataPreviewBox.Bounds.Height > 0 ? DataPreviewBox.Bounds.Height : 110;
        var width = DataPreviewBox.Bounds.Width > 0 ? DataPreviewBox.Bounds.Width : 860;
        var lines = Math.Clamp((int)Math.Floor((height - 14) / 16.0), 2, 20);
        var charsPerLine = Math.Max(24, (int)Math.Floor((width - 26) / 6.0));
        var charBudget = lines * charsPerLine;
        DataPreviewText.Text = _pathData.Length > charBudget ? _pathData[..charBudget] : _pathData;
        ToolTip.SetTip(DataPreviewText, _pathData.Length > 1200 ? _pathData[..1200] + "…" : _pathData);
    }

    private async Task CopyPathDataAsync()
    {
        if (_pathData.Length == 0 || _disposed)
        {
            return;
        }

        try
        {
            if (WriteClipboardOverride is { } writer)
            {
                await writer(_pathData).ConfigureAwait(true);
            }
            else
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                    ?? throw new InvalidOperationException(Strings.clipboard_unavailable.CurrentValue);
                await clipboard.SetTextAsync(_pathData).ConfigureAwait(true);
            }

            CopyStatusText.Text = Strings.convert_copied_format.CurrentValue;
            CopyToast.IsVisible = true;
            _statusTimer.Stop();
            _statusTimer.Start();
        }
        catch (Exception ex)
        {
            _pluginContext.Log.Warn($"复制 Path 数据失败：{ex.GetType().Name}");
            CopyStatusText.Text = Strings.convert_copy_failed.CurrentValue;
            CopyToast.IsVisible = true;
            _statusTimer.Stop();
            _statusTimer.Start();
        }
    }

    private void OnStatusTimerTick(object? sender, EventArgs e)
    {
        _statusTimer.Stop();
        CopyStatusText.Text = string.Empty;
        CopyToast.IsVisible = false;
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e) => _ = CopyPathDataAsync();

    private void OnRootKeyDown(object? sender, KeyEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Source is not Button)
        {
            e.Handled = true;
            _ = CopyPathDataAsync();
        }
    }

    private void OnRootAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _ = EnsureInitialPanelFocusAsync();
    }

    private async Task EnsureInitialPanelFocusAsync()
    {
        try
        {
            await _context.Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && !RootBorder.IsKeyboardFocusWithin)
                {
                    RootBorder.Focus();
                }
            }).ConfigureAwait(false);

            await Task.Delay(160, _layoutCts.Token).ConfigureAwait(false);
            await _context.Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && !RootBorder.IsKeyboardFocusWithin)
                {
                    RootBorder.Focus();
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // 面板卸载或宿主未挂载时忽略。
        }
    }
}

