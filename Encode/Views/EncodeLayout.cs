using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using XTools.Contracts;
using Encode.Services;
using Encode.Localization;

namespace Encode.Views;

/// <summary>
/// 编码转换面板：顶部模式 / 方向 / 字符集选择，中间上下两个等宽文本框（上可编辑、下只读），
/// 底部显示字符数、字节数、错误提示与「交换并反向」「复制结果」「清空」。
/// Encoding panel: mode/direction/charset selectors on top, two stacked monospace text boxes in the middle
/// (editable input above, read-only output below), and char/byte counts, error status plus swap/copy/clear at the bottom.
/// </summary>
internal sealed partial class EncodeLayout : UserControl, ILayout
{
    internal const int DebounceMilliseconds = 150;

    private static string InputTooLargeMessage =>
        Strings.encode_encode_layout_072.CurrentValue;

    private static string ManualHintMessage =>
        Strings.encode_encode_layout_071.CurrentValue;

    private static string NulWarningMessage =>
        Strings.encode_encode_layout_070.CurrentValue;

    /// <summary>
    /// 文本框在宿主里保持透明：FluentAvalonia 的 TextBox 会按这些资源键画底色和边框。
    /// Keeps text boxes transparent inside the host: FluentAvalonia paints their fill and borders from these keys.
    /// </summary>
    private static readonly string[] TextBoxSurfaceKeys =
    {
        "TextControlBackground",
        "TextControlBackgroundPointerOver",
        "TextControlBackgroundFocused",
        "TextControlBackgroundDisabled",
        "TextControlBorderBrush",
        "TextControlBorderBrushPointerOver",
        "TextControlBorderBrushFocused",
        "TextControlBorderBrushDisabled",
    };

    private readonly ILayoutContext _context;
    private readonly IPluginLogger _log;
    private readonly EncodePalette _palette;
    private readonly Border _root;
    private readonly ComboBox _modeBox;
    private readonly ComboBox _directionBox;
    private readonly ComboBox _charsetBox;
    private readonly TextBox _inputBox;
    private readonly TextBox _outputBox;
    private readonly TextBlock _statsText;
    private readonly TextBlock _statusText;
    private readonly Button _swapButton;
    private readonly Button _copyButton;
    private readonly Button _clearButton;

    private CodecMode _mode;
    private CodecDirection _direction;
    private CharsetKind _charset;
    private CancellationTokenSource? _cts;
    private int _version;
    private bool _suppressInput;
    private bool _suppressOptions;
    private bool _disposed;
    private bool _hasResult;
    private string _resultText = string.Empty;
    private bool _resultHasNul;

    public EncodeLayout(ILayoutContext context, EncodeInitialState initial)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(initial);
        _context = context;
        _log = context.Plugin.Log;
        _palette = new EncodePalette();
        _mode = initial.Mode;
        _direction = initial.Direction;
        _charset = initial.Charset;
        InitializeComponent();
        _root = RootBorder;
        _modeBox = ModeBoxView;
        _directionBox = DirectionBoxView;
        _charsetBox = CharsetBoxView;
        _inputBox = InputBoxView;
        _outputBox = OutputBoxView;
        _statsText = StatsTextView;
        _statusText = StatusTextView;
        _swapButton = SwapButtonView;
        _copyButton = CopyButtonView;
        _clearButton = ClearButtonView;

        _suppressOptions = true;
        try
        {
            _modeBox.ItemsSource = new[]
            {
                "Base64",
                "HEX",
                Strings.encode_encode_layout_069.CurrentValue,
                Strings.encode_encode_layout_068.CurrentValue,
            };
            _directionBox.ItemsSource = new[]
            {
                Strings.encode_encode_layout_066.CurrentValue,
                Strings.encode_encode_layout_065.CurrentValue,
            };
            _charsetBox.ItemsSource = new[] { "UTF-8", "UTF-16LE", "GBK", "GB18030" };
            _modeBox.SelectedIndex = (int)_mode;
            _directionBox.SelectedIndex = (int)_direction;
            _charsetBox.SelectedIndex = (int)_charset;
        }
        finally
        {
            _suppressOptions = false;
        }

        foreach (var key in TextBoxSurfaceKeys)
        {
            _inputBox.Resources[key] = Brushes.Transparent;
            _outputBox.Resources[key] = Brushes.Transparent;
        }
        _inputBox.Text = initial.Text;
        _outputBox.Text = string.Empty;

        UpdateOptionAvailability();

        _inputBox.PropertyChanged += OnInputPropertyChanged;
        _modeBox.SelectionChanged += OnModeChanged;
        _directionBox.SelectionChanged += OnDirectionChanged;
        _charsetBox.SelectionChanged += OnCharsetChanged;
        _swapButton.Click += OnSwapClick;
        _copyButton.Click += OnCopyClick;
        _clearButton.Click += OnClearClick;
        _root.AddHandler(InputElement.KeyDownEvent, OnRootKeyDown, RoutingStrategies.Tunnel);
        _root.AttachedToVisualTree += OnAttachedToVisualTree;

        ScheduleConversion(manual: false);
    }

    public Control Root => _root;

    public string? SearchBoxPlaceholder => null;

    // 供 EncodeProbe 驱动界面控件做自动化断言，不属于公开插件契约。
    internal TextBox InputBox => _inputBox;

    internal TextBox OutputBox => _outputBox;

    internal ComboBox ModeBox => _modeBox;

    internal ComboBox DirectionBox => _directionBox;

    internal ComboBox CharsetBox => _charsetBox;

    internal Button SwapButton => _swapButton;

    internal Button CopyButton => _copyButton;

    internal Button ClearButton => _clearButton;

    internal TextBlock StatsText => _statsText;

    internal TextBlock StatusText => _statusText;

    internal CodecMode CurrentMode => _mode;

    internal CodecDirection CurrentDirection => _direction;

    internal CharsetKind CurrentCharset => _charset;

    internal bool HasResult => _hasResult;

    internal string ResultText => _resultText;

    /// <summary>立即执行一次转换（Ctrl+Enter 与超过 64 KiB 时的手动执行）。</summary>
    internal void ExecuteNow()
    {
        if (_disposed)
        {
            return;
        }

        ScheduleConversion(manual: true);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _version++;
        CancelPending();

        _root.AttachedToVisualTree -= OnAttachedToVisualTree;
        _root.RemoveHandler(InputElement.KeyDownEvent, OnRootKeyDown);
        _inputBox.PropertyChanged -= OnInputPropertyChanged;
        _modeBox.SelectionChanged -= OnModeChanged;
        _directionBox.SelectionChanged -= OnDirectionChanged;
        _charsetBox.SelectionChanged -= OnCharsetChanged;
        _swapButton.Click -= OnSwapClick;
        _copyButton.Click -= OnCopyClick;
        _clearButton.Click -= OnClearClick;

        _hasResult = false;
        _resultText = string.Empty;
        _resultHasNul = false;
        _inputBox.Text = string.Empty;
        _outputBox.Text = string.Empty;
        _root.Child = null;
        _log.Debug("编码转换面板已释放。");
        return ValueTask.CompletedTask;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _root.AttachedToVisualTree -= OnAttachedToVisualTree;
        if (!_disposed)
        {
            _inputBox.Focus();
        }
    }

    private void OnRootKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            ExecuteNow();
        }
    }

    private void OnInputPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_suppressInput || _disposed || e.Property != TextBox.TextProperty)
        {
            return;
        }

        // 使用属性变更而不是 TextChanged：文本一变化就同步作废旧结果，不等下一次调度。
        ScheduleConversion(manual: false);
    }

    private void OnModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressOptions || _disposed)
        {
            return;
        }

        var index = _modeBox.SelectedIndex;
        if (index < 0 || index > (int)CodecMode.Unicode)
        {
            return;
        }

        var mode = (CodecMode)index;
        if (mode == _mode)
        {
            return;
        }

        _mode = mode;
        UpdateOptionAvailability();
        ScheduleConversion(manual: false);
    }

    private void OnDirectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressOptions || _disposed)
        {
            return;
        }

        var index = _directionBox.SelectedIndex;
        if (index < 0 || index > (int)CodecDirection.Decode)
        {
            return;
        }

        var direction = (CodecDirection)index;
        if (direction == _direction)
        {
            return;
        }

        _direction = direction;
        ScheduleConversion(manual: false);
    }

    private void OnCharsetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressOptions || _disposed)
        {
            return;
        }

        var index = _charsetBox.SelectedIndex;
        if (index < 0 || index > (int)CharsetKind.Gb18030)
        {
            return;
        }

        var charset = (CharsetKind)index;
        if (charset == _charset)
        {
            return;
        }

        _charset = charset;
        ScheduleConversion(manual: false);
    }

    private void UpdateOptionAvailability()
    {
        var charsetEnabled = _mode is CodecMode.Base64 or CodecMode.Hex;
        _charsetBox.IsEnabled = charsetEnabled;
        ToolTip.SetTip(
            _charsetBox,
            charsetEnabled
                ? Strings.encode_encode_layout_043.CurrentValue
                : Strings.encode_encode_layout_042.CurrentValue);
    }

    private void OnSwapClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || !_hasResult || !_swapButton.IsEnabled)
        {
            return;
        }

        var nextDirection = _direction == CodecDirection.Encode
            ? CodecDirection.Decode
            : CodecDirection.Encode;

        _suppressInput = true;
        try
        {
            _inputBox.Text = _resultText;
            _inputBox.CaretIndex = 0;
        }
        finally
        {
            _suppressInput = false;
        }

        _direction = nextDirection;
        _suppressOptions = true;
        try
        {
            _directionBox.SelectedIndex = (int)nextDirection;
        }
        finally
        {
            _suppressOptions = false;
        }

        ScheduleConversion(manual: false);
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || !_hasResult || _resultText.Length == 0 || _resultHasNul)
        {
            return;
        }

        _context.Close(new CommandAction.CopyText(_resultText));
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _suppressInput = true;
        try
        {
            _inputBox.Text = string.Empty;
            _inputBox.CaretIndex = 0;
        }
        finally
        {
            _suppressInput = false;
        }

        ScheduleConversion(manual: false);
        if (!_disposed)
        {
            _inputBox.Focus();
        }
    }

    private void ScheduleConversion(bool manual)
    {
        if (_disposed)
        {
            return;
        }

        var version = ++_version;
        CancelPending();
        InvalidateResult();

        var text = _inputBox.Text ?? string.Empty;
        _statsText.Text = string.Format(Strings.encode_encode_layout_041.CurrentValue, text.Length);

        if (text.Length == 0)
        {
            SetStatus(EncodeInputParser.DefaultHint, StatusTone.Hint);
            return;
        }

        if (text.Length > CodecLimits.MaxInputUtf8Bytes)
        {
            SetStatus(InputTooLargeMessage, StatusTone.Error);
            return;
        }

        var utf8Bytes = Encoding.UTF8.GetByteCount(text);
        if (utf8Bytes > CodecLimits.MaxInputUtf8Bytes)
        {
            SetStatus(InputTooLargeMessage, StatusTone.Error);
            return;
        }

        if (!manual && utf8Bytes > CodecLimits.ManualThresholdUtf8Bytes)
        {
            SetStatus(ManualHintMessage, StatusTone.Warning);
            return;
        }

        SetStatus(Strings.encode_encode_layout_040.CurrentValue, StatusTone.Working);

        var request = new CodecRequest(_mode, _direction, _charset, text);
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = RunConversionAsync(request, version, manual, cts.Token);
    }

    private async Task RunConversionAsync(CodecRequest request, int version, bool manual, CancellationToken token)
    {
        try
        {
            if (!manual)
            {
                await Task.Delay(DebounceMilliseconds, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            var result = await Task.Run(() => CodecService.Convert(request, token), token).ConfigureAwait(false);
            PostIfCurrent(version, () => ApplyResult(result));
        }
        catch (OperationCanceledException)
        {
            // 输入或选项已变化 / 面板已释放，旧任务直接丢弃。
        }
        catch (Exception ex)
        {
            // 日志只记录错误类型，不记录用户原文。
            var errorType = ex.GetType().Name;
            _log.Error($"转换任务异常：{errorType}");
            PostIfCurrent(version, () => ApplyUnexpectedFailure(errorType));
        }
    }

    private void PostIfCurrent(int version, Action action) => _context.Dispatcher.Post(() =>
    {
        if (_disposed || version != _version)
        {
            return;
        }

        action();
    });

    private void ApplyResult(CodecResult result)
    {
        var inputLength = _inputBox.Text?.Length ?? 0;
        if (result.Success)
        {
            _hasResult = true;
            _resultText = result.Value;
            _resultHasNul = result.HasNul;
            _outputBox.Text = result.Value;
            _statsText.Text = string.Format(Strings.encode_encode_layout_039.CurrentValue, inputLength, result.ByteCount);
            var exceedsInputLimit = result.OutputUtf8Bytes > CodecLimits.MaxInputUtf8Bytes;
            _swapButton.IsEnabled = result.Value.Length > 0 && !exceedsInputLimit;
            _copyButton.IsEnabled = result.Value.Length > 0 && !result.HasNul;

            if (exceedsInputLimit)
            {
                SetStatus(
                    result.HasNul
                        ? Strings.encode_encode_layout_038.CurrentValue
                        : Strings.encode_encode_layout_037.CurrentValue,
                    StatusTone.Warning);
            }
            else if (result.HasNul)
            {
                SetStatus(NulWarningMessage, StatusTone.Warning);
            }
            else
            {
                SetStatus(Strings.encode_encode_layout_036.CurrentValue, StatusTone.Success);
            }

            _log.Debug(
                $"转换完成：模式={_mode}，方向={_direction}，字符集={_charset}，输入字符={inputLength}，输出字符={result.Value.Length}，字节={result.ByteCount}");
        }
        else
        {
            InvalidateResult();
            _statsText.Text = string.Format(Strings.encode_encode_layout_035.CurrentValue, inputLength);
            var error = result.Error;
            SetStatus(error?.Message ?? Strings.encode_encode_layout_034.CurrentValue, StatusTone.Error);
            _log.Warn(
                $"转换失败：模式={_mode}，方向={_direction}，字符集={_charset}，位置={error?.Position ?? 0}");
        }
    }

    private void ApplyUnexpectedFailure(string errorType)
    {
        InvalidateResult();
        var inputLength = _inputBox.Text?.Length ?? 0;
        _statsText.Text = string.Format(Strings.encode_encode_layout_033.CurrentValue, inputLength);
        SetStatus(
            string.Format(Strings.encode_encode_layout_032.CurrentValue, errorType),
            StatusTone.Error);
    }

    private void InvalidateResult()
    {
        _hasResult = false;
        _resultText = string.Empty;
        _resultHasNul = false;
        if (_outputBox.Text is { Length: > 0 })
        {
            _outputBox.Text = string.Empty;
        }

        _swapButton.IsEnabled = false;
        _copyButton.IsEnabled = false;
    }

    private void CancelPending()
    {
        var cts = _cts;
        _cts = null;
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

        cts.Dispose();
    }

    private void SetStatus(string message, StatusTone tone)
    {
        _statusText.Text = message;
        _statusText.Foreground = tone switch
        {
            StatusTone.Error => _palette.Error,
            StatusTone.Warning => _palette.Warning,
            StatusTone.Success => _palette.Success,
            StatusTone.Working => _palette.AccentText,
            _ => _palette.TertiaryText,
        };
    }

    private enum StatusTone
    {
        Hint,
        Working,
        Success,
        Warning,
        Error,
    }
}
