using AwAUI.Platform;
using AwAUI.UI;
using XTools.Contracts;
using Color.Localization;
using Color.Services;

namespace Color.Views;

internal sealed class RecentSwatchItem
{
    public required string Hex { get; init; }
    public required RgbColor Color { get; init; }
    public string Tooltip => string.Format(Strings.color_color_layout_034.CurrentValue, Hex);
}

/// <summary>颜色转换面板 AwAUI 视图；视觉结构在 ColorPanelView.awaui，样式在 Styles/Color.css。</summary>
public partial class ColorPanelView : Component
{
    private const int ClearConfirmSeconds = 3;
    private readonly ILayoutContext _context;
    private readonly IPluginLogger _log;
    private readonly ColorStore _store;
    private readonly string[] _formatItems = ["HEX", "RGB", "HSL"];
    private readonly Ref<Element> _inputRef = new();

    private string _inputText;
    private List<string> _recent;
    private RgbColor _color;
    private bool _hasValidColor;
    private CopyFormat _format;
    private int _formatIndex;
    private string _statusText = string.Empty;
    private bool _statusError;
    private string _hexText = "—";
    private string _rgbText = "—";
    private string _hslText = "—";
    private string _clearText = Strings.color_color_layout_033.CurrentValue;
    private DateTime _clearArmedUntil;
    private CancellationTokenSource? _clearTimeout;
    private bool _disposed;

    internal ColorPanelView(ILayoutContext context, IPluginLogger log, ColorStore store, ColorInitialState initial)
    {
        _context = context;
        _log = log;
        _store = store;
        PluginStyles.EnsureRegistered();
        _format = store.LoadFormat();
        _formatIndex = (int)_format;
        _recent = store.LoadRecent().ToList();
        _inputText = initial.InputText;
        ValidateAndUpdate();
        ScheduleInitialFocus();
    }

    public Node RenderNodes() => Build();
    internal Action? RefreshRequested { get; set; }
    internal bool IsDisposed => _disposed;
    internal bool HasValidColor => _hasValidColor;
    internal RgbColor CurrentColor => _color;
    internal CopyFormat CurrentFormat => _format;
    internal bool IsClearArmed => DateTime.UtcNow < _clearArmedUntil;
    internal IReadOnlyList<string> RecentColors => _recent;
    internal string InputText => _inputText;
    internal string StatusText => _statusText;
    internal string HexText => _hexText;
    internal string RgbText => _rgbText;
    internal string HslText => _hslText;
    internal string ClearText => _clearText;
    internal int FormatIndex => _formatIndex;
    internal IReadOnlyList<RecentSwatchItem> RecentItems => _recent
        .Select(hex => ColorCodec.TryParse(hex, out var color, out _)
            ? new RecentSwatchItem { Hex = hex, Color = color }
            : null)
        .Where(item => item is not null)
        .Select(item => item!)
        .ToArray();

    private string SwatchButtonClass => _hasValidColor ? "col-swatch-btn" : "col-swatch-btn is-invalid";
    private string StatusClass => _statusError ? "col-status is-error" : "col-status";
    private string SwatchAria => string.Format(Strings.color_color_layout_035.CurrentValue, ColorCodec.FormatName(_format));

    internal void SetInputText(string text)
    {
        if (_disposed) return;
        _inputText = text ?? string.Empty;
        ValidateAndUpdate();
        RequestRender();
    }

    internal void TriggerDefaultCopy()
    {
        if (!_disposed && _hasValidColor) CopyWithFormat(_format);
    }

    internal void CopyHex() { if (_hasValidColor) CopyWithFormat(CopyFormat.Hex); }
    internal void CopyRgb() { if (_hasValidColor) CopyWithFormat(CopyFormat.Rgb); }
    internal void CopyHsl() { if (_hasValidColor) CopyWithFormat(CopyFormat.Hsl); }

    internal void SetFormatIndex(int index)
    {
        if (_disposed || index < 0 || index > (int)CopyFormat.Hsl || index == _formatIndex) return;
        _format = (CopyFormat)index;
        _formatIndex = index;
        _store.SaveFormat(_format);
        UpdateValidStatus();
        _log.Debug($"默认复制格式已切换为 {ColorCodec.FormatName(_format)}。");
        RequestRender();
    }

    internal void SelectRecent(string hex)
    {
        if (_disposed) return;
        _inputText = hex;
        ValidateAndUpdate();
        FocusInputCaretEnd();
        RequestRender();
    }

    internal void ClearRecentAction()
    {
        if (_disposed || _recent.Count == 0) return;
        if (!IsClearArmed)
        {
            ResetClearButton();
            _clearArmedUntil = DateTime.UtcNow.AddSeconds(ClearConfirmSeconds);
            _clearTimeout = new CancellationTokenSource();
            _ = ExpireClearConfirmationAsync(_clearTimeout.Token);
            _clearText = Strings.color_color_layout_039.CurrentValue;
            _log.Debug("清空历史等待确认。");
            RequestRender();
            return;
        }

        _recent = _store.ClearRecent().ToList();
        ResetClearButton();
        if (_recent.Count == 0) _recent = [];
        _log.Info($"最近颜色历史已清空，剩余 {_recent.Count} 色。");
        RequestRender();
    }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        ResetClearButton();
        RefreshRequested = null;
        _log.Debug("颜色面板已释放。");
    }

    private void OnInputChanged(InputEvent e) => SetInputText(e.Value);

    private void OnRootKeyDown(KeyEvent e)
    {
        if (e.Key == "Enter" && !e.IsComposing && e.Target is InputElement)
        {
            e.PreventDefault();
            e.StopPropagation();
            TriggerDefaultCopy();
        }
    }

    private void OnSwatchClick(PointerEvent e) => TriggerDefaultCopy();
    private void OnHexCopyClick(PointerEvent e) => CopyHex();
    private void OnRgbCopyClick(PointerEvent e) => CopyRgb();
    private void OnHslCopyClick(PointerEvent e) => CopyHsl();
    private void OnFormatChanged(int index) => SetFormatIndex(index);
    private void OnClearClick(PointerEvent e) => ClearRecentAction();

    private void ValidateAndUpdate()
    {
        if (_disposed) return;
        if (ColorCodec.TryParse(_inputText, out var color, out var error))
        {
            _hasValidColor = true;
            _color = color;
            _hexText = color.Hex;
            _rgbText = color.RgbText;
            _hslText = color.HslText;
            _statusError = false;
            UpdateValidStatus();
        }
        else
        {
            _hasValidColor = false;
            _hexText = "—";
            _rgbText = "—";
            _hslText = "—";
            _statusText = error ?? Strings.color_color_layout_037.CurrentValue;
            _statusError = true;
        }
    }

    private void UpdateValidStatus()
    {
        if (!_hasValidColor) return;
        _statusText = string.Format(Strings.color_color_layout_036.CurrentValue, ColorCodec.FormatName(_format));
        _statusError = false;
    }

    private void CopyWithFormat(CopyFormat format)
    {
        if (_disposed || !_hasValidColor) return;
        var text = ColorCodec.Format(_color, format);
        _recent = _store.AddRecent(_color).ToList();
        ResetClearButton();
        _log.Debug($"颜色面板已复制，格式 {ColorCodec.FormatName(format)}，历史 {_recent.Count} 色。");
        _context.Close(new CommandAction.CopyText(text));
        RequestRender();
    }

    private async Task ExpireClearConfirmationAsync(CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(ClearConfirmSeconds), token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        _context.Dispatcher.Post(() =>
        {
            if (_disposed || token.IsCancellationRequested) return;
            ResetClearButton();
            RequestRender();
        });
    }

    private void ResetClearButton()
    {
        _clearTimeout?.Cancel();
        _clearTimeout?.Dispose();
        _clearTimeout = null;
        _clearArmedUntil = DateTime.MinValue;
        _clearText = Strings.color_color_layout_033.CurrentValue;
    }

    private void OnDrawSwatch(DrawingSurfacePaintContext context)
    {
        if (!_hasValidColor) return;
        context.DrawingContext.FillRoundRect(new AwAUI.RoundRect(context.ContentBox, 7), new AwAUI.Graphics.Paint(AwAUI.Color.FromRgb(_color.R, _color.G, _color.B)));
    }

    private static void OnDrawRecent(DrawingSurfacePaintContext context, RecentSwatchItem item)
    {
        context.DrawingContext.FillRoundRect(new AwAUI.RoundRect(context.ContentBox, 5), new AwAUI.Graphics.Paint(AwAUI.Color.FromRgb(item.Color.R, item.Color.G, item.Color.B)));
    }

    private void ScheduleInitialFocus()
    {
        _context.Dispatcher.Post(() =>
        {
            FocusInputSelectAll();
            _context.Dispatcher.Post(() => { if (!_disposed) FocusInputSelectAll(); });
        });
    }

    private void FocusInputSelectAll()
    {
        if (_inputRef.Current is not InputElement input) return;
        try { input.Focus(); input.SelectAll(); } catch { }
    }

    private void FocusInputCaretEnd()
    {
        if (_inputRef.Current is not InputElement input) return;
        try { input.Focus(); input.SetSelectionRange(input.Value.Length, input.Value.Length); } catch { }
    }

    private void RequestRender()
    {
        if (!_disposed) RefreshRequested?.Invoke();
    }
}
