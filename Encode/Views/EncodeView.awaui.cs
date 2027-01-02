using System.Text;
using AwAUI.Platform;
using AwAUI.UI;
using XTools.Contracts;
using Encode.Localization;
using Encode.Services;

namespace Encode.Views;

internal enum EncodeStatusTone
{
    Hint,
    Working,
    Success,
    Warning,
    Error,
}

/// <summary>编码转换面板的 AwAUI 节点视图与状态逻辑；界面标记在 EncodeView.awaui。</summary>
public partial class EncodeView : Component
{
    internal const int DebounceMilliseconds = 150;

    private readonly Ref<Element> _inputCard = new();
    private readonly ILayoutContext _context;
    private readonly IPluginLogger _log;
    private readonly string[] _modeItems;
    private readonly string[] _directionItems;
    private readonly string[] _charsetItems;

    private CodecMode _mode;
    private CodecDirection _direction;
    private CharsetKind _charset;
    private int _modeIndex;
    private int _directionIndex;
    private int _charsetIndex;
    private bool _charsetEnabled;

    private string _inputText;
    private string _outputText = string.Empty;
    private string _statusText;
    private string _statsText;
    private EncodeStatusTone _statusTone = EncodeStatusTone.Hint;
    private bool _hasResult;
    private string _resultText = string.Empty;
    private bool _resultHasNul;
    private bool _canSwap;
    private bool _canCopy;

    private CancellationTokenSource? _cts;
    private int _version;
    private bool _disposed;
    private bool _started;

    public EncodeView(ILayoutContext context, EncodeInitialState initial)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(initial);
        PluginStyles.EnsureRegistered();
        _context = context;
        _log = context.Plugin.Log;
        _mode = initial.Mode;
        _direction = initial.Direction;
        _charset = initial.Charset;
        _inputText = initial.Text ?? string.Empty;
        _modeIndex = (int)_mode;
        _directionIndex = (int)_direction;
        _charsetIndex = (int)_charset;
        _charsetEnabled = _mode is CodecMode.Base64 or CodecMode.Hex;

        _modeItems =
        [
            "Base64",
            "HEX",
            Strings.encode_encode_layout_069.CurrentValue,
            Strings.encode_encode_layout_068.CurrentValue,
        ];
        _directionItems =
        [
            Strings.encode_encode_layout_066.CurrentValue,
            Strings.encode_encode_layout_065.CurrentValue,
        ];
        _charsetItems = ["UTF-8", "UTF-16LE", "GBK", "GB18030"];

        _statsText = string.Format(Strings.encode_encode_layout_041.CurrentValue, 0);
        _statusText = EncodeInputParser.DefaultHint;
    }

    public Node RenderNodes() => Build();

    internal Action? RefreshRequested { get; set; }

    internal string InputText
    {
        get => _inputText;
        set
        {
            var text = value ?? string.Empty;
            if (_inputText == text) return;
            _inputText = text;
            ScheduleConversion(manual: false);
        }
    }

    internal string OutputText => _outputText;
    internal int ModeIndex
    {
        get => _modeIndex;
        set
        {
            if (value < 0 || value > (int)CodecMode.Unicode || value == _modeIndex) return;
            _modeIndex = value;
            _mode = (CodecMode)value;
            UpdateOptionAvailability();
            ScheduleConversion(manual: false);
        }
    }
    internal int DirectionIndex
    {
        get => _directionIndex;
        set
        {
            if (value < 0 || value > (int)CodecDirection.Decode || value == _directionIndex) return;
            _directionIndex = value;
            _direction = (CodecDirection)value;
            ScheduleConversion(manual: false);
        }
    }
    internal int CharsetIndex
    {
        get => _charsetIndex;
        set
        {
            if (value < 0 || value > (int)CharsetKind.Gb18030 || value == _charsetIndex) return;
            _charsetIndex = value;
            _charset = (CharsetKind)value;
            ScheduleConversion(manual: false);
        }
    }

    internal bool CharsetEnabled => _charsetEnabled;
    internal bool CanSwap => _canSwap;
    internal bool CanCopy => _canCopy;
    internal bool HasResult => _hasResult;
    internal string ResultText => _resultText;
    internal string StatusText => _statusText;
    internal string StatsText => _statsText;
    internal CodecMode CurrentMode => _mode;
    internal CodecDirection CurrentDirection => _direction;
    internal CharsetKind CurrentCharset => _charset;

    internal void StartView()
    {
        if (_started || _disposed) return;
        _started = true;
        _context.Dispatcher.Post(FocusInput);
        ScheduleConversion(manual: false);
    }

    internal void ExecuteNow()
    {
        if (_disposed) return;
        ScheduleConversion(manual: true);
    }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        _version++;
        CancelPending();
        RefreshRequested = null;
        _inputText = string.Empty;
        _outputText = string.Empty;
        _resultText = string.Empty;
        _canSwap = false;
        _canCopy = false;
        _hasResult = false;
    }

    private string StatusClass => _statusTone switch
    {
        EncodeStatusTone.Working => "enc-status is-working",
        EncodeStatusTone.Success => "enc-status is-success",
        EncodeStatusTone.Warning => "enc-status is-warning",
        EncodeStatusTone.Error => "enc-status is-error",
        _ => "enc-status is-hint",
    };

    private void RequestRender()
    {
        if (!_disposed) RefreshRequested?.Invoke();
    }

    private void OnInputTextChanged(string text)
    {
        if (_disposed) return;
        text ??= string.Empty;
        if (text == _inputText) return;
        _inputText = text;
        ScheduleConversion(manual: false);
    }

    private void OnModeChanged(int index)
    {
        if (_disposed || index == _modeIndex || index < 0 || index > (int)CodecMode.Unicode) return;
        _modeIndex = index;
        _mode = (CodecMode)index;
        UpdateOptionAvailability();
        ScheduleConversion(manual: false);
    }

    private void OnDirectionChanged(int index)
    {
        if (_disposed || index == _directionIndex || index < 0 || index > (int)CodecDirection.Decode) return;
        _directionIndex = index;
        _direction = (CodecDirection)index;
        ScheduleConversion(manual: false);
    }

    private void OnCharsetChanged(int index)
    {
        if (_disposed || index == _charsetIndex || index < 0 || index > (int)CharsetKind.Gb18030) return;
        _charsetIndex = index;
        _charset = (CharsetKind)index;
        ScheduleConversion(manual: false);
    }

    private void OnRootKeyDown(KeyEvent e)
    {
        if (!e.IsComposing && e.Key == "Enter" && (e.Modifiers & KeyModifiers.Control) != 0)
        {
            e.PreventDefault();
            e.StopPropagation();
            ExecuteNow();
        }
    }

    private void OnSwapClick(PointerEvent e)
    {
        if (_disposed || !_hasResult || !_canSwap) return;
        var nextDirection = _direction == CodecDirection.Encode
            ? CodecDirection.Decode
            : CodecDirection.Encode;
        _inputText = _resultText;
        _direction = nextDirection;
        _directionIndex = (int)nextDirection;
        ScheduleConversion(manual: false);
    }

    private void OnCopyClick(PointerEvent e)
    {
        if (_disposed || !_hasResult || _resultText.Length == 0 || _resultHasNul || !_canCopy) return;
        _context.Close(new CommandAction.CopyText(_resultText));
    }

    private void OnClearClick(PointerEvent e)
    {
        if (_disposed) return;
        _inputText = string.Empty;
        ScheduleConversion(manual: false);
        FocusInput();
    }

    private void FocusInput()
    {
        if (!_disposed && _inputCard.Current is { } card)
            FindInput(card)?.Focus();

        static InputElement? FindInput(Element element)
        {
            if (element is InputElement input) return input;
            foreach (var child in element.Children)
                if (FindInput(child) is { } field) return field;
            return null;
        }
    }

    private void UpdateOptionAvailability()
    {
        _charsetEnabled = _mode is CodecMode.Base64 or CodecMode.Hex;
    }

    private void ScheduleConversion(bool manual)
    {
        if (_disposed) return;
        var version = ++_version;
        CancelPending();
        InvalidateResult();
        var text = _inputText ?? string.Empty;
        _statsText = string.Format(Strings.encode_encode_layout_041.CurrentValue, text.Length);

        if (text.Length == 0)
        {
            SetStatus(EncodeInputParser.DefaultHint, EncodeStatusTone.Hint);
            RequestRender();
            return;
        }

        if (text.Length > CodecLimits.MaxInputUtf8Bytes)
        {
            SetStatus(Strings.encode_encode_layout_072.CurrentValue, EncodeStatusTone.Error);
            RequestRender();
            return;
        }

        var utf8Bytes = Encoding.UTF8.GetByteCount(text);
        if (utf8Bytes > CodecLimits.MaxInputUtf8Bytes)
        {
            SetStatus(Strings.encode_encode_layout_072.CurrentValue, EncodeStatusTone.Error);
            RequestRender();
            return;
        }

        if (!manual && utf8Bytes > CodecLimits.ManualThresholdUtf8Bytes)
        {
            SetStatus(Strings.encode_encode_layout_071.CurrentValue, EncodeStatusTone.Warning);
            RequestRender();
            return;
        }

        SetStatus(Strings.encode_encode_layout_040.CurrentValue, EncodeStatusTone.Working);
        RequestRender();

        var request = new CodecRequest(_mode, _direction, _charset, text);
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = RunConversionAsync(request, version, manual, cts.Token);
    }

    private async Task RunConversionAsync(CodecRequest request, int version, bool manual, CancellationToken token)
    {
        try
        {
            if (!manual) await Task.Delay(DebounceMilliseconds, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = await Task.Run(() => CodecService.Convert(request, token), token).ConfigureAwait(false);
            PostIfCurrent(version, () => ApplyResult(result));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            var errorType = ex.GetType().Name;
            _log.Error($"转换任务异常：{errorType}");
            PostIfCurrent(version, () => ApplyUnexpectedFailure(errorType));
        }
    }

    private void PostIfCurrent(int version, Action action) => _context.Dispatcher.Post(() =>
    {
        if (_disposed || version != _version) return;
        action();
    });

    private void ApplyResult(CodecResult result)
    {
        var inputLength = _inputText.Length;
        if (result.Success)
        {
            _hasResult = true;
            _resultText = result.Value;
            _resultHasNul = result.HasNul;
            _outputText = result.Value;
            _statsText = string.Format(Strings.encode_encode_layout_039.CurrentValue, inputLength, result.ByteCount);
            var exceedsInputLimit = result.OutputUtf8Bytes > CodecLimits.MaxInputUtf8Bytes;
            _canSwap = result.Value.Length > 0 && !exceedsInputLimit;
            _canCopy = result.Value.Length > 0 && !result.HasNul;

            if (exceedsInputLimit)
            {
                SetStatus(
                    result.HasNul ? Strings.encode_encode_layout_038.CurrentValue : Strings.encode_encode_layout_037.CurrentValue,
                    EncodeStatusTone.Warning);
            }
            else if (result.HasNul)
            {
                SetStatus(Strings.encode_encode_layout_070.CurrentValue, EncodeStatusTone.Warning);
            }
            else
            {
                SetStatus(Strings.encode_encode_layout_036.CurrentValue, EncodeStatusTone.Success);
            }
            _log.Debug($"转换完成：模式={_mode}，方向={_direction}，字符集={_charset}，输入字符={inputLength}，输出字符={result.Value.Length}，字节={result.ByteCount}");
        }
        else
        {
            InvalidateResult();
            _statsText = string.Format(Strings.encode_encode_layout_035.CurrentValue, inputLength);
            SetStatus(result.Error?.Message ?? Strings.encode_encode_layout_034.CurrentValue, EncodeStatusTone.Error);
            _log.Warn($"转换失败：模式={_mode}，方向={_direction}，字符集={_charset}，位置={result.Error?.Position ?? 0}");
        }
        RequestRender();
    }

    private void ApplyUnexpectedFailure(string errorType)
    {
        InvalidateResult();
        _statsText = string.Format(Strings.encode_encode_layout_033.CurrentValue, _inputText.Length);
        SetStatus(string.Format(Strings.encode_encode_layout_032.CurrentValue, errorType), EncodeStatusTone.Error);
        RequestRender();
    }

    private void InvalidateResult()
    {
        _hasResult = false;
        _resultText = string.Empty;
        _resultHasNul = false;
        _outputText = string.Empty;
        _canSwap = false;
        _canCopy = false;
    }

    private void CancelPending()
    {
        var cts = _cts;
        _cts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void SetStatus(string message, EncodeStatusTone tone)
    {
        _statusText = message;
        _statusTone = tone;
    }
}
