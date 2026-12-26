using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Screenshot.Capture;
using Screenshot.Localization;
using DrawingPoint = System.Drawing.PointF;

namespace Screenshot.Views;

/// <summary>
/// 整图标注蒙版：为全屏截图或长截图创建大小合适的无边框窗口，按比例缩放图片后直接标注。
/// 窗口与工具栏骨架定义在 XAML，代码后置负责尺寸计算、标注交互和保存。
/// </summary>
internal sealed partial class MaskAnnotationWindow : Window
{
    private readonly AnnotationView _view;
    private readonly AnnotationToolbar _toolbar;
    private readonly Action<byte[]?> _complete;
    private bool _finished;
    private bool _saving;

    public MaskAnnotationWindow(byte[] png, bool showLongShot, Action<byte[]?> complete)
    {
        InitializeComponent();
        _complete = complete;
        _view = new AnnotationView(png)
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextRequested = PromptForTextAsync,
        };
        _toolbar = Toolbar;
        _toolbar.SetLongShotVisible(showLongShot);
        _toolbar.SettingsChanged += ApplyToolbarSettings;
        _toolbar.UndoRequested += () => _view.Undo();
        _toolbar.ClearRequested += () => _view.Clear();
        _toolbar.SaveRequested += SaveAnnotation;
        _toolbar.CancelRequested += Cancel;
        _toolbar.ConfirmRequested += Confirm;

        var monitor = ScreenGeometry.MonitorUnderCursor();
        var monitorScale = monitor.Scale > 0 ? monitor.Scale : 1.0;
        var workWidth = monitor.WorkArea.Width / monitorScale;
        var workHeight = monitor.WorkArea.Height / monitorScale;
        var maxWidth = Math.Max(560, workWidth * 0.92);
        var maxHeight = Math.Max(420, workHeight * 0.88);

        const double padding = 24;
        const double toolbarReserve = 156;
        var availableWidth = Math.Max(320, maxWidth - (padding * 2));
        var availableHeight = Math.Max(240, maxHeight - toolbarReserve - padding);

        var naturalWidth = Math.Max(1, _view.ImageWidth / monitorScale);
        var naturalHeight = Math.Max(1, _view.ImageHeight / monitorScale);
        var fitScale = Math.Min(1, Math.Min(availableWidth / naturalWidth, availableHeight / naturalHeight));
        var wholeWidth = naturalWidth * fitScale;
        var wholeHeight = naturalHeight * fitScale;

        // 长图整张缩小时太窄则改为按可读宽度缩放并纵向滚动。
        var scrollable = wholeWidth < 320 && naturalHeight > naturalWidth;
        double displayWidth;
        double displayHeight;
        if (scrollable)
        {
            displayWidth = Math.Min(availableWidth, Math.Max(360, Math.Min(naturalWidth, 900)));
            displayHeight = naturalHeight * (displayWidth / naturalWidth);
            Width = Math.Clamp(displayWidth + (padding * 2), 560, maxWidth);
            Height = maxHeight;
        }
        else
        {
            displayWidth = wholeWidth;
            displayHeight = wholeHeight;
            Width = Math.Clamp(Math.Max(560, displayWidth + (padding * 2)), 560, maxWidth);
            Height = Math.Clamp(displayHeight + toolbarReserve + padding, 380, maxHeight);
        }

        _view.Width = displayWidth;
        _view.Height = displayHeight;
        Position = new PixelPoint(
            monitor.WorkArea.X + (int)Math.Round((monitor.WorkArea.Width - (Width * monitorScale)) / 2),
            monitor.WorkArea.Y + (int)Math.Round((monitor.WorkArea.Height - (Height * monitorScale)) / 2));

        if (scrollable)
        {
            TallPreview.Content = _view;
            TallPreview.IsVisible = true;
        }
        else
        {
            FitPreviewHost.Child = _view;
        }

        ApplyToolbarSettings();
        KeyDown += OnKeyDown;
        Closed += OnClosed;
    }

    private void ApplyToolbarSettings() =>
        _view.SetTool(_toolbar.CurrentTool, _toolbar.CurrentColor, _toolbar.CurrentThickness);

    private async Task<string?> PromptForTextAsync(DrawingPoint position)
    {
        _ = position;
        var dialog = new TextInputWindow();
        return await dialog.ShowDialog<string?>(this);
    }

    private async void SaveAnnotation()
    {
        if (_finished || _saving)
        {
            return;
        }

        _saving = true;
        try
        {
            var png = _view.RenderPng();
            var path = await ImageSavePicker.PickAndSaveAsync(this, png);
            if (path is null || _finished)
            {
                return;
            }

            // Already saved to the chosen path. Skip the default clipboard and file commit.
            Finish(null);
        }
        catch (Exception exception)
        {
            if (!_finished)
            {
                _toolbar.ShowMessage(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, exception.Message));
            }
        }
        finally
        {
            _saving = false;
        }
    }

    private void Confirm()
    {
        if (_finished)
        {
            return;
        }

        byte[] png;
        try
        {
            png = _view.RenderPng();
        }
        catch
        {
            return;
        }

        Finish(png);
    }

    private void Cancel() => Finish(null);

    private void Finish(byte[]? result)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        _complete(result);
        Close();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Confirm();
        }
        else if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _view.Undo();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        KeyDown -= OnKeyDown;
        Closed -= OnClosed;
        _toolbar.SettingsChanged -= ApplyToolbarSettings;
        _view.Dispose();
        if (!_finished)
        {
            _finished = true;
            _complete(null);
        }
    }
}
