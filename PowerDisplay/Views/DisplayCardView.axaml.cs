using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerDisplay.Services;

namespace PowerDisplay.Views;

/// <summary>
/// 一台显示器的亮度卡片：显示名称、接口来源、百分比与滑块。
/// 拖动只更新本地显示，松手后（滚轮和键盘停顿约 120ms 后）再交给控制器的合并队列写入显示器；只有来自指针 / 滚轮 /
/// 键盘的改动才会提交，控件挂载时的程序化数值回写不会误写进硬件。
/// Brightness card for one display: name, interface note, percentage and slider. Dragging only updates
/// local text; on release or after a short wheel/keyboard pause the value goes into the controller's coalescing queue. Only changes
/// driven by pointer, wheel or keyboard are committed, so programmatic value write-backs during template
/// application never reach the hardware.
/// </summary>
public sealed partial class DisplayCardView : UserControl
{
    private readonly DispatcherTimer _timer;
    private readonly EventHandler<PointerPressedEventArgs> _pointerHandler;
    private readonly EventHandler<PointerWheelEventArgs> _wheelHandler;
    private readonly EventHandler<KeyEventArgs> _keyHandler;

    private DisplayMonitor? _monitor;
    private Action<DisplayCardView, int>? _onCommit;
    private int? _desired;
    private bool _dirty;
    private bool _syncing;
    private bool _wheelOrKeyActive;
    private IPointer? _dragPointer;

    public DisplayCardView()
    {
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _pointerHandler = OnPointerPressed;
        _wheelHandler = OnPointerWheelChanged;
        _keyHandler = OnKeyDown;

        BrightnessSlider.ValueChanged += OnValueChanged;
        BrightnessSlider.AddHandler(InputElement.PointerPressedEvent, _pointerHandler, RoutingStrategies.Tunnel);
        BrightnessSlider.AddHandler(InputElement.PointerWheelChangedEvent, _wheelHandler, RoutingStrategies.Tunnel);
        BrightnessSlider.AddHandler(InputElement.KeyDownEvent, _keyHandler, RoutingStrategies.Tunnel);
        BrightnessSlider.AddHandler(InputElement.PointerReleasedEvent, OnSliderReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        BrightnessSlider.PointerCaptureLost += OnSliderCaptureLost;
        _timer.Tick += OnTick;
    }

    internal DisplayMonitor? Monitor => _monitor;

    internal void Initialize(DisplayMonitor monitor, Action<DisplayCardView, int> onCommit)
    {
        _monitor = monitor;
        _onCommit = onCommit;
        NameText.Text = monitor.Name;
        ToolTip.SetTip(NameText, monitor.Name);
        DetailText.Text = $"DDC/CI · {monitor.GdiDeviceName}";
        Sync();
    }

    /// <summary>把滑块同步到显示器的真实亮度；等待写入生效期间保留用户刚拖到的值。</summary>
    internal void Sync()
    {
        var monitor = _monitor;
        if (monitor is null)
        {
            return;
        }

        var actual = monitor.Percent;
        if (_desired is int desired)
        {
            if (desired != actual)
            {
                return;
            }

            _desired = null;
        }

        ApplySlider(actual);
        PercentText.Text = $"{actual}%";
    }

    /// <summary>写入失败后放弃未生效的目标值，让滑块回到显示器真实亮度。</summary>
    internal void RevertPending()
    {
        _desired = null;
        _dirty = false;
        _wheelOrKeyActive = false;
        _timer.Stop();

        var monitor = _monitor;
        if (monitor is null)
        {
            return;
        }

        var actual = monitor.Percent;
        ApplySlider(actual);
        PercentText.Text = $"{actual}%";
    }

    /// <summary>联动调节时由面板调用：把滑块移到目标百分比（不触发再次提交）。</summary>
    internal void SetDesired(int percent)
    {
        _desired = percent;
        _dirty = false;
        _wheelOrKeyActive = false;
        _timer.Stop();
        ApplySlider(percent);
        PercentText.Text = $"{percent}%";
    }

    /// <summary>布局结束时解绑所有事件并丢弃引用。</summary>
    internal void Detach()
    {
        _timer.Stop();
        BrightnessSlider.ValueChanged -= OnValueChanged;
        BrightnessSlider.RemoveHandler(InputElement.PointerPressedEvent, _pointerHandler);
        BrightnessSlider.RemoveHandler(InputElement.PointerWheelChangedEvent, _wheelHandler);
        BrightnessSlider.RemoveHandler(InputElement.KeyDownEvent, _keyHandler);
        BrightnessSlider.RemoveHandler(InputElement.PointerReleasedEvent, OnSliderReleased);
        BrightnessSlider.PointerCaptureLost -= OnSliderCaptureLost;
        _dragPointer = null;
        _timer.Tick -= OnTick;
        _monitor = null;
        _onCommit = null;
    }

    private void ApplySlider(int percent)
    {
        _syncing = true;
        if (Math.Abs(BrightnessSlider.Value - percent) > 0.001)
        {
            BrightnessSlider.Value = percent;
        }

        _syncing = false;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(BrightnessSlider).Properties.IsLeftButtonPressed)
        {
            _dragPointer = e.Pointer;
            _timer.Stop();
        }
    }

    private void OnSliderReleased(object? sender, PointerReleasedEventArgs e) => FinishDrag(e.Pointer);

    private void OnSliderCaptureLost(object? sender, PointerCaptureLostEventArgs e) => FinishDrag(e.Pointer);

    private void FinishDrag(IPointer pointer)
    {
        if (_dragPointer != pointer)
        {
            return;
        }

        _dragPointer = null;
        CommitPending();
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e) => _wheelOrKeyActive = true;

    private void OnKeyDown(object? sender, KeyEventArgs e) => _wheelOrKeyActive = true;

    private void OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        if (_dragPointer is null && !_wheelOrKeyActive)
        {
            // 非用户操作引起的数值变化（例如模板套用时的默认值回写）：丢弃并恢复真实亮度，避免把 0 写进显示器。
            // A non-user value change (for example a template default write-back): drop it and restore the real
            // brightness so 0 is never written to the display by accident.
            Sync();
            return;
        }

        var value = (int)Math.Round(e.NewValue, MidpointRounding.AwayFromZero);
        PercentText.Text = $"{value}%";
        _desired = value;
        _dirty = true;
        if (_dragPointer is null)
        {
            _timer.Stop();
            _timer.Start();
        }
    }

    private void OnTick(object? sender, EventArgs e) => CommitPending();

    private void CommitPending()
    {
        _timer.Stop();
        _wheelOrKeyActive = false;
        if (!_dirty)
        {
            return;
        }

        _dirty = false;
        var value = _desired;
        if (value is int percent)
        {
            _onCommit?.Invoke(this, percent);
        }
    }
}
