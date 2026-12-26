using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using XTools.Contracts;
using Color.Services;
using Color.Localization;

namespace Color.Views;

/// <summary>面板初始状态：带入的色值文本（已解析 color 前缀或回退默认色）。</summary>
internal sealed record ColorInitialState(string InputText);

/// <summary>
/// 颜色转换面板：左侧大色块与可编辑输入，右侧 HEX、RGB、HSL 三行与各自复制按钮，
/// 下方最近颜色色块、默认复制格式选择与需确认的清空历史按钮。
/// Color panel: large swatch and editable input on the left; HEX, RGB and HSL rows with copy buttons on the right;
/// recent color swatches, default copy format selector and a confirm-to-clear history button below.
/// </summary>
internal sealed partial class ColorLayout : UserControl, ILayout
{
    internal const string FallbackHex = "#0099FF";
    private const int ClearConfirmSeconds = 3;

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

    private static readonly string[] CommandKeywords =
    [
        "color", "palette", "convert", "hex", "rgb",
        "调色板", "颜色转换", "色值",
    ];

    private readonly ILayoutContext _context;
    private readonly IPluginLogger _log;
    private readonly ColorStore _store;
    private readonly ColorTheme _theme;
    private readonly Border _root;
    private readonly Button _swatchButton;
    private readonly Border _swatchBorder;
    private readonly TextBlock _swatchOverlayText;
    private readonly TextBox _inputBox;
    private readonly TextBlock _statusText;
    private readonly SelectableTextBlock _hexValue;
    private readonly SelectableTextBlock _rgbValue;
    private readonly SelectableTextBlock _hslValue;
    private readonly Button _hexCopyButton;
    private readonly Button _rgbCopyButton;
    private readonly Button _hslCopyButton;
    private readonly ComboBox _formatBox;
    private readonly Button _clearButton;
    private readonly TextBlock _clearButtonText;
    private readonly WrapPanel _recentPanel;
    private readonly TextBlock _recentEmptyText;
    private readonly List<(RecentColorButton Button, EventHandler<string> Handler)> _recentButtons = [];

    private List<string> _recent;
    private RgbColor _color;
    private bool _hasValidColor;
    private CopyFormat _format;
    private bool _suppressInput;
    private bool _disposed;
    private DateTime _clearArmedUntil;

    public ColorLayout(
        ILayoutContext context,
        IPluginContext plugin,
        ColorStore store,
        ColorInitialState initial)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plugin);
        _context = context;
        _log = plugin.Log;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _theme = new ColorTheme();
        _format = _store.LoadFormat();
        _recent = _store.LoadRecent().ToList();

        InitializeComponent();
        _root = RootBorder;
        _swatchButton = SwatchButtonView;
        _swatchBorder = SwatchBorderView;
        _swatchOverlayText = SwatchOverlayTextView;
        _inputBox = InputBoxView;
        _statusText = StatusTextView;
        _hexValue = HexValueView;
        _rgbValue = RgbValueView;
        _hslValue = HslValueView;
        _hexCopyButton = HexCopyButtonView;
        _rgbCopyButton = RgbCopyButtonView;
        _hslCopyButton = HslCopyButtonView;
        _formatBox = FormatBoxView;
        _clearButton = ClearButtonView;
        _clearButtonText = ClearButtonTextView;
        _recentPanel = RecentPanelView;
        _recentEmptyText = RecentEmptyTextView;

        _inputBox.Text = initial.InputText;
        foreach (var key in TextBoxSurfaceKeys)
        {
            _inputBox.Resources[key] = Brushes.Transparent;
        }

        _formatBox.ItemsSource = new[] { "HEX", "RGB", "HSL" };
        _formatBox.SelectedIndex = (int)_format;

        _inputBox.PropertyChanged += OnInputPropertyChanged;
        _inputBox.KeyDown += OnInputKeyDown;
        _root.AttachedToVisualTree += OnAttachedToVisualTree;

        RefreshRecent();
        ValidateAndUpdate();

    }

    public Control Root => _root;

    public string? SearchBoxPlaceholder => null;

    // 以下供 ColorProbe 驱动界面做自动化断言，不属于公开插件契约。
    internal TextBox InputBox => _inputBox;

    internal Button SwatchButton => _swatchButton;

    internal Border SwatchBorder => _swatchBorder;

    internal TextBlock StatusText => _statusText;

    internal SelectableTextBlock HexValue => _hexValue;

    internal SelectableTextBlock RgbValue => _rgbValue;

    internal SelectableTextBlock HslValue => _hslValue;

    internal Button HexCopyButton => _hexCopyButton;

    internal Button RgbCopyButton => _rgbCopyButton;

    internal Button HslCopyButton => _hslCopyButton;

    internal ComboBox FormatBox => _formatBox;

    internal Button ClearButton => _clearButton;

    internal WrapPanel RecentPanel => _recentPanel;

    internal bool HasValidColor => _hasValidColor;

    internal RgbColor CurrentColor => _color;

    internal CopyFormat CurrentFormat => _format;

    internal bool IsClearArmed => DateTime.UtcNow < _clearArmedUntil;

    internal IReadOnlyList<string> RecentColors => _recent;

    /// <summary>
    /// 解析命令输入：剥离 color 前缀；纯命令词视为无输入并回退最近颜色或默认 #0099FF；其余作为色值文本保留。
    /// Parses command input: strips the color prefix; bare command words mean no input and fall back to the recent color or #0099FF;
    /// everything else is preserved as color text.
    /// </summary>
    internal static bool TryStripCommandPrefix(string? text, out string remainder)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        foreach (var keyword in CommandKeywords.OrderByDescending(static value => value.Length))
        {
            if (trimmed.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
                && (trimmed.Length == keyword.Length || char.IsWhiteSpace(trimmed[keyword.Length])))
            {
                remainder = trimmed[keyword.Length..].Trim();
                return true;
            }
        }

        remainder = trimmed;
        return false;
    }

    internal static ColorInitialState ParseInitialInput(string? text, IReadOnlyList<string> recent)
    {
        var candidate = TryStripCommandPrefix(text, out var remainder)
            ? remainder
            : text?.Trim() ?? string.Empty;

        if (candidate.Length == 0)
        {
            var fallback = recent.Count > 0 ? recent[0] : FallbackHex;
            return new ColorInitialState(fallback);
        }

        return new ColorInitialState(candidate);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _root.AttachedToVisualTree -= OnAttachedToVisualTree;
        _inputBox.PropertyChanged -= OnInputPropertyChanged;
        _inputBox.KeyDown -= OnInputKeyDown;
        ClearRecentButtons();
        _root.Child = null;
        _log.Debug("颜色面板已释放。");
        return ValueTask.CompletedTask;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _root.AttachedToVisualTree -= OnAttachedToVisualTree;
        if (!_disposed)
        {
            _inputBox.Focus();
            _inputBox.SelectAll();
        }
    }

    private void OnInputPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_suppressInput || _disposed || e.Property != TextBox.TextProperty)
        {
            return;
        }

        ValidateAndUpdate();
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (_disposed || e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (_hasValidColor)
        {
            CopyWithFormat(_format);
        }
    }

    private void OnSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || !_hasValidColor)
        {
            return;
        }

        CopyWithFormat(_format);
    }

    private void OnHexCopyClick(object? sender, RoutedEventArgs e)
    {
        if (!_disposed && _hasValidColor)
        {
            CopyWithFormat(CopyFormat.Hex);
        }
    }

    private void OnRgbCopyClick(object? sender, RoutedEventArgs e)
    {
        if (!_disposed && _hasValidColor)
        {
            CopyWithFormat(CopyFormat.Rgb);
        }
    }

    private void OnHslCopyClick(object? sender, RoutedEventArgs e)
    {
        if (!_disposed && _hasValidColor)
        {
            CopyWithFormat(CopyFormat.Hsl);
        }
    }

    private void OnFormatChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var index = _formatBox.SelectedIndex;
        if (index < 0 || index > (int)CopyFormat.Hsl)
        {
            return;
        }

        var format = (CopyFormat)index;
        if (format == _format)
        {
            return;
        }

        _format = format;
        _store.SaveFormat(format);
        UpdateSwatchTip();
        UpdateValidStatus();
        _log.Debug($"默认复制格式已切换为 {ColorCodec.FormatName(format)}。");
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || _recent.Count == 0)
        {
            return;
        }

        if (!IsClearArmed)
        {
            _clearArmedUntil = DateTime.UtcNow.AddSeconds(ClearConfirmSeconds);
            SetButtonText(_clearButton, Strings.color_color_layout_039.CurrentValue);
            ToolTip.SetTip(
                _clearButton,
                Strings.color_color_layout_038.CurrentValue);
            _log.Debug("清空历史等待确认。");
            return;
        }

        _clearArmedUntil = DateTime.MinValue;
        _recent = _store.ClearRecent().ToList();
        ResetClearButton();
        RefreshRecent();
        _log.Info($"最近颜色历史已清空，剩余 {_recent.Count} 色。");
    }

    private void CopyWithFormat(CopyFormat format)
    {
        if (_disposed || !_hasValidColor)
        {
            return;
        }

        var text = ColorCodec.Format(_color, format);
        _recent = _store.AddRecent(_color).ToList();
        _clearArmedUntil = DateTime.MinValue;
        ResetClearButton();
        RefreshRecent();
        _log.Debug($"颜色面板已复制，格式 {ColorCodec.FormatName(format)}，历史 {_recent.Count} 色。");
        _context.Close(new CommandAction.CopyText(text));
    }

    private void ValidateAndUpdate()
    {
        if (_disposed)
        {
            return;
        }

        var text = _inputBox.Text ?? string.Empty;
        if (ColorCodec.TryParse(text, out var color, out var error))
        {
            _hasValidColor = true;
            _color = color;
            _swatchBorder.Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B));
            _swatchBorder.BorderBrush = _theme.WellBorder;
            _swatchOverlayText.IsVisible = false;
            _swatchButton.IsEnabled = true;
            _hexValue.Text = color.Hex;
            _rgbValue.Text = color.RgbText;
            _hslValue.Text = color.HslText;
            _hexCopyButton.IsEnabled = true;
            _rgbCopyButton.IsEnabled = true;
            _hslCopyButton.IsEnabled = true;
            UpdateSwatchTip();
            UpdateValidStatus();
        }
        else
        {
            _hasValidColor = false;
            _swatchBorder.Background = _theme.Well;
            _swatchBorder.BorderBrush = _theme.Error;
            _swatchOverlayText.IsVisible = true;
            _swatchButton.IsEnabled = false;
            _hexValue.Text = "—";
            _rgbValue.Text = "—";
            _hslValue.Text = "—";
            _hexCopyButton.IsEnabled = false;
            _rgbCopyButton.IsEnabled = false;
            _hslCopyButton.IsEnabled = false;
            _statusText.Text = error ?? Strings.color_color_layout_037.CurrentValue;
            _statusText.Foreground = _theme.Error;
        }
    }

    private void UpdateValidStatus()
    {
        if (!_hasValidColor)
        {
            return;
        }

        _statusText.Text = string.Format(Strings.color_color_layout_036.CurrentValue, ColorCodec.FormatName(_format));
        _statusText.Foreground = _theme.SecondaryText;
    }

    private void UpdateSwatchTip() =>
        ToolTip.SetTip(
            _swatchButton,
            string.Format(Strings.color_color_layout_035.CurrentValue, ColorCodec.FormatName(_format)));

    private void RefreshRecent()
    {
        ClearRecentButtons();
        _recentEmptyText.IsVisible = _recent.Count == 0;
        foreach (var hex in _recent)
        {
            if (!ColorCodec.TryParse(hex, out var color, out _))
            {
                continue;
            }

            var button = new RecentColorButton(
                hex,
                color,
                _theme.WellBorder,
                string.Format(Strings.color_color_layout_034.CurrentValue, hex));
            EventHandler<string> handler = (_, value) => OnRecentClick(value);
            button.Selected += handler;
            _recentButtons.Add((button, handler));
            _recentPanel.Children.Add(button);
        }

        _clearButton.IsEnabled = _recent.Count > 0;
        if (_recent.Count == 0)
        {
            ResetClearButton();
        }
    }

    private void ClearRecentButtons()
    {
        foreach (var (button, handler) in _recentButtons)
        {
            button.Selected -= handler;
        }

        _recentButtons.Clear();
        _recentPanel.Children.Clear();
    }

    private void OnRecentClick(string hex)
    {
        if (_disposed)
        {
            return;
        }

        _suppressInput = true;
        try
        {
            _inputBox.Text = hex;
            _inputBox.CaretIndex = hex.Length;
        }
        finally
        {
            _suppressInput = false;
        }

        ValidateAndUpdate();
        _inputBox.Focus();
    }

    private void ResetClearButton()
    {
        SetButtonText(_clearButton, Strings.color_color_layout_033.CurrentValue);
        ToolTip.SetTip(
            _clearButton,
            Strings.color_color_layout_032.CurrentValue);
    }

    private void SetButtonText(Button button, string text)
    {
        _ = button;
        _clearButtonText.Text = text;
    }
}
