using System.Globalization;
using AwAUI.UI;
using AwAUI.Platform;
using AwAUI.Svg;
using IconPacks.Gallery.Localization;
using IconPacks.Gallery.Services;
using XTools.Contracts;

namespace IconPacks.Gallery.Views;

/// <summary>
/// convertShapetoPath 面板（AwAUI）：左侧用宿主矢量解码器渲染原始 SVG，右侧按原 viewBox 渲染 svg_union 的 PathData。
/// 仅输出 Path 数据，复用与画廊一致的数据框和悬停复制交互。
/// </summary>
public partial class ConvertShapeToPathView : Component
{
    private ILayoutContext? _context;
    private IPluginContext? _pluginContext;
    private SvgUnionConverter? _converter;
    private CancellationTokenSource _layoutCts = new();

    private string _pathData = string.Empty;
    private ImageSource? _originalImage;
    private ImageSource? _convertedImage;
    private string? _sourceFilePath;
    private string? _lastErrorMessage;
    private string _originalFileName = string.Empty;
    private string _originalPlaceholder = Strings.convert_empty_hint.CurrentValue;
    private string _pathPlaceholder = Strings.convert_empty_path_hint.CurrentValue;
    private string _statusBadgeText = Strings.convert_empty_title.CurrentValue;
    private bool _statusIsError;
    private string _copyStatusText = string.Empty;
    private int _loadVersion;
    private bool _isConverting;
    private bool _disposed;
    internal Action? RefreshRequested { get; set; }
    private void RequestRender() { if (!_disposed) RefreshRequested?.Invoke(); }
    private bool _dataPreviewHovered;
    private int _copyToastVersion;
    private Task _pendingLoadTask = Task.CompletedTask;
    private double _previewWidth = 860;
    private double _previewHeight = 110;

    private readonly Ref<Element> _rootRef = new();

    public ConvertShapeToPathView()
    {
        PluginStyles.EnsureRegistered();
    }

    internal ConvertShapeToPathView(ILayoutContext context, IPluginContext pluginContext, SvgUnionConverter converter, string? initialSvgPath = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _pluginContext = pluginContext ?? throw new ArgumentNullException(nameof(pluginContext));
        _converter = converter ?? throw new ArgumentNullException(nameof(converter));
        _layoutCts.Dispose();
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        if (!string.IsNullOrWhiteSpace(initialSvgPath))
        {
            _pendingLoadTask = LoadCoreAsync(initialSvgPath);
        }
    }

    internal Node LayoutRoot => this;

    public Node RenderNodes() => Build();
    internal string? LayoutPlaceholder => null;

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        _loadVersion++;
        _originalImage = null;
        _convertedImage = null;
        _pathData = string.Empty;
        RefreshRequested = null;
        try { _layoutCts.Cancel(); } catch (ObjectDisposedException) { }
        try { _layoutCts.Dispose(); } catch (ObjectDisposedException) { }
    }

    internal void StartView()
    {
        MeasurePreviewBoxSoon();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, _layoutCts.Token).ConfigureAwait(false);
                await _context!.Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || IsInsidePanelFocus()) return;
                    try { _rootRef.Current?.Focus(); } catch { }
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }


    private bool IsInsidePanelFocus()
    {
        if (_rootRef.Current is not { } rootEl) return false;
        var stack = new Stack<Element>();
        stack.Push(rootEl);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur.IsFocused) return true;
            foreach (var child in cur.Children) stack.Push(child);
        }
        return false;
    }

    private void MeasurePreviewBoxSoon()
    {
        var token = _layoutCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token).ConfigureAwait(false);
                await _context!.Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed) return;
                    var box = FindDataPreviewElement(_rootRef.Current);
                    if (box is null) return;
                    var r = box.GetBoundingClientRect();
                    if (r.Width > 0 && r.Height > 0 && (Math.Abs(r.Width - _previewWidth) > 2 || Math.Abs(r.Height - _previewHeight) > 2))
                    {
                        _previewWidth = r.Width;
                        _previewHeight = r.Height;
                        RequestRender();
                    }
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    private static Element? FindDataPreviewElement(Element? node)
    {
        if (node is null) return null;
        if (node.HasClass("ipc-data-preview")) return node;
        foreach (var child in node.Children)
            if (FindDataPreviewElement(child) is { } found) return found;
        return null;
    }

    internal void OnReceiveSearchText(string text)
    {
        // 转换面板只读取附件中的 SVG 文件，不跟随启动器文本变化（与原版一致）。
    }

    private string ThemeAccent()
    {
        try
        {
            return _context?.ResolveThemeColor("--xt-accent-ink", "#005A9C") ?? "#005A9C";
        }
        catch { return "#005A9C"; }
    }

    internal SvgDocument? ConvertIconDoc => PathPreviewSvg.IconDocument("M6.99 11L3 15l3.99 4v-3H14v-2H6.99v-3zM21 9l-3.99-4v3H10v2h7.01v3L21 9z", ThemeAccent());
    internal SvgDocument? CopyDoc => PathPreviewSvg.IconDocument(Paths.Copy, ThemeAccent());

    private string StatusBadgeClass => "ipc-status";
    private string StatusTextClass => _statusIsError ? "ipc-status-text is-error" : "ipc-status-text";

    internal string PathDataValue => _pathData;
    internal string? SourceFilePath => _sourceFilePath;
    internal string? LastErrorMessage => _lastErrorMessage;
    internal bool IsConverting => _isConverting;
    internal Task PendingLoadTask => _pendingLoadTask;
    internal ImageSource? OriginalImage => _originalImage;
    internal ImageSource? ConvertedImage => _convertedImage;
    internal string StatusBadgeText => _statusBadgeText;
    internal string StatusTextValue => _copyStatusText;
    internal bool CopyToastVisible => !string.IsNullOrEmpty(_copyStatusText);
    internal bool CopyEnabled => _pathData.Length > 0 && !_disposed;
    internal string PathLengthText => string.Format(CultureInfo.CurrentCulture, Strings.convert_path_length_format.CurrentValue, _pathData.Length);
    internal string OriginalFileName => _originalFileName;
    internal string OriginalPlaceholder => _originalPlaceholder;
    internal string PathPlaceholder => _pathPlaceholder;
    internal bool DataPreviewHovered => _dataPreviewHovered;
    internal Func<string, Task>? WriteClipboardOverride { get; set; }
    internal string FullDataPreview => _pathData;

    internal string DataPreviewText
    {
        get
        {
            if (_pathData.Length == 0) return string.Empty;
            var lines = Math.Clamp((int)Math.Floor((_previewHeight - 14) / 16.0), 2, 20);
            var charsPerLine = Math.Max(24, (int)Math.Floor((_previewWidth - 26) / 6.0));
            var budget = lines * charsPerLine;
            return _pathData.Length > budget ? _pathData[..budget] : _pathData;
        }
    }

    internal Task LoadSvgFileAsync(string? svgFilePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pendingLoadTask = LoadCoreAsync(svgFilePath);
        return _pendingLoadTask;
    }

    private void ApplyOnUi(Action action)
    {
        if (_disposed) return;
        var dispatcher = _context?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.InvokeAsync(action).GetAwaiter().GetResult();
        else
            action();
    }

    private async Task LoadCoreAsync(string? svgFilePath)
    {
        if (_disposed) return;
        var version = ++_loadVersion;
        if (string.IsNullOrWhiteSpace(svgFilePath))
        {
            ApplyOnUi(ShowEmptyState);
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(svgFilePath.Trim());
        }
        catch (Exception ex)
        {
            ApplyOnUi(() => ShowInputError(svgFilePath, Strings.convert_invalid_svg.CurrentValue, ex.Message));
            return;
        }

        if (!SvgUnionConverter.IsSvgFile(fullPath))
        {
            ApplyOnUi(() => ShowInputError(fullPath, Strings.convert_invalid_svg.CurrentValue, null));
            return;
        }

        if (!File.Exists(fullPath))
        {
            ApplyOnUi(() => ShowInputError(fullPath, Strings.convert_file_missing.CurrentValue, null));
            return;
        }

        ApplyOnUi(() =>
        {
            _sourceFilePath = fullPath;
            _isConverting = true;
            _lastErrorMessage = null;
            ClearResultForLoad();
            _originalFileName = Path.GetFileName(fullPath);
            _originalPlaceholder = Strings.convert_status_rendering.CurrentValue;
            _pathPlaceholder = Strings.convert_status_converting.CurrentValue;
            SetStatusText(Strings.convert_status_converting.CurrentValue, isError: false);
            RequestRender();
        });

        var nativeTask = Task.Run(() => _converter!.ConvertWithViewBox(fullPath), CancellationToken.None);
        var previewTask = Task.Run(() => PathPreviewSvg.FileImage(fullPath), CancellationToken.None);

        string? convertedPath = null;
        SvgViewBox? viewBox = null;
        Exception? convertError = null;
        try
        {
            (convertedPath, viewBox) = await nativeTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            convertError = ex;
        }

        ApplyOnUi(() =>
        {
            if (_disposed || version != _loadVersion) return;
            if (convertError is not null) ShowConversionError(convertError, fullPath);
            else if (!ApplyPathData(convertedPath!, viewBox)) ShowConversionError(new InvalidDataException("Generated path data could not be parsed."), fullPath);
            RequestRender();
        });

        ImageSource? previewResult = null;
        try { previewResult = await previewTask.ConfigureAwait(false); }
        catch (Exception ex) { _pluginContext?.Log.Warn($"原始 SVG 预览解码失败：{ex.GetType().Name}"); }

        ApplyOnUi(() =>
        {
            if (_disposed || version != _loadVersion) return;
            ApplyOriginalPreview(previewResult);
            _isConverting = false;
            RequestRender();
        });
    }

    private bool ApplyPathData(string pathData, SvgViewBox? viewBox)
    {
        try
        {
            _pathData = pathData;
            _convertedImage = PathPreviewSvg.PathImage(pathData, viewBox, ThemeAccent());
            _pathPlaceholder = string.Empty;
            _copyStatusText = string.Empty;
            SetStatusText(string.Format(CultureInfo.CurrentCulture, Strings.convert_status_ready_format.CurrentValue, pathData.Length), isError: false);
            return true;
        }
        catch (Exception)
        {
            _pathData = string.Empty;
            _convertedImage = null;
            return false;
        }
    }

    private void ApplyOriginalPreview(ImageSource? image)
    {
        if (image is not null)
        {
            _originalImage = image;
            _originalPlaceholder = string.Empty;
            return;
        }
        _originalImage = null;
        _originalPlaceholder = Strings.convert_preview_failed.CurrentValue;
    }

    private void ShowConversionError(Exception error, string fullPath)
    {
        _isConverting = false;
        _lastErrorMessage = DescribeError(error);
        _pathData = string.Empty;
        _convertedImage = null;
        _pathPlaceholder = _lastErrorMessage;
        SetStatusText(_lastErrorMessage, isError: true);
        _pluginContext?.Log.Warn($"SVG 转 PathData 失败（{error.GetType().Name}）：{Path.GetFileName(fullPath)}");
    }

    private void ShowInputError(string path, string message, string? detail)
    {
        _sourceFilePath = null;
        _isConverting = false;
        _lastErrorMessage = message;
        ClearResultForLoad();
        _originalFileName = Path.GetFileName(path.Trim());
        _originalPlaceholder = message;
        _pathPlaceholder = message;
        SetStatusText(message, isError: true);
    }

    private void ShowEmptyState()
    {
        _sourceFilePath = null;
        _isConverting = false;
        _lastErrorMessage = null;
        ClearResultForLoad();
        _originalFileName = string.Empty;
        _originalPlaceholder = Strings.convert_empty_hint.CurrentValue;
        _pathPlaceholder = Strings.convert_empty_path_hint.CurrentValue;
        SetStatusText(Strings.convert_empty_title.CurrentValue, isError: false);
    }

    private void ClearResultForLoad()
    {
        _pathData = string.Empty;
        _originalImage = null;
        _convertedImage = null;
        _copyStatusText = string.Empty;
    }

    private void SetStatusText(string text, bool isError)
    {
        _statusBadgeText = text;
        _statusIsError = isError;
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

    internal async Task CopyPathDataAsync()
    {
        if (_pathData.Length == 0 || _disposed) return;
        try
        {
            if (WriteClipboardOverride is { } writer)
            {
                await writer(_pathData).ConfigureAwait(true);
            }
            else
            {
                var clipboard = Root?.Platform.Clipboard ?? throw new InvalidOperationException(Strings.clipboard_unavailable.CurrentValue);
                var ok = await clipboard.SetTextAsync(_pathData).ConfigureAwait(true);
                if (!ok) throw new InvalidOperationException(Strings.clipboard_unavailable.CurrentValue);
            }
            if (_disposed) return;
            _copyStatusText = Strings.convert_copied_format.CurrentValue;
            ShowCopyToastBriefly();
        }
        catch (Exception ex)
        {
            _pluginContext?.Log.Warn($"复制 Path 数据失败：{ex.GetType().Name}");
            if (_disposed) return;
            _copyStatusText = Strings.convert_copy_failed.CurrentValue;
            ShowCopyToastBriefly();
        }
        if (!_disposed && IsMounted) RequestRender();
    }

    private void ShowCopyToastBriefly()
    {
        var version = ++_copyToastVersion;
        var token = _layoutCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1800, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed || version != _copyToastVersion) return;
                ApplyOnUi(() =>
                {
                    if (_disposed || version != _copyToastVersion) return;
                    _copyStatusText = string.Empty;
                    RequestRender();
                });
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    private void OnCopyClick(PointerEvent e)
    {
        e.StopPropagation();
        _ = CopyPathDataAsync();
    }

    private void OnPreviewEnter() { _dataPreviewHovered = true; RequestRender(); }
    private void OnPreviewLeave() { _dataPreviewHovered = false; RequestRender(); }

    private void OnRootKeyDown(KeyEvent e)
    {
        if (_disposed || e.IsComposing) return;
        var ctrl = (e.Modifiers & KeyModifiers.Control) != 0;
        if (e.Key == "Enter" && !ctrl && e.Target?.Tag != "button")
        {
            e.PreventDefault();
            e.StopPropagation();
            _ = CopyPathDataAsync();
        }
    }

    internal bool HandleKeyForTest(string key, KeyModifiers modifiers, bool fromButton = false)
    {
        if (_disposed || key != "Enter" || (modifiers & KeyModifiers.Control) != 0 || fromButton) return false;
        _ = CopyPathDataAsync();
        return true;
    }

    internal void SetPreviewHoverForTest(bool hovered)
    {
        if (hovered) OnPreviewEnter(); else OnPreviewLeave();
    }
}
