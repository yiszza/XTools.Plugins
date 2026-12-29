using System.Drawing;
using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Capture;
using Screenshot.Localization;

namespace Screenshot.Views;

internal sealed class MaskAnnotationWindow : ScreenshotWindowBase
{
    private readonly AnnotationEditorModel _editor;
    private readonly AnnotationToolbarModel _toolbar;
    private readonly Action<byte[]?> _complete;
    private bool _finished, _saving;

    public MaskAnnotationWindow(byte[] png, bool showLongShot, Action<byte[]?> complete)
        : this(CreateModel(png), new AnnotationToolbarModel(showLongShot), complete) { }

    private MaskAnnotationWindow(AnnotationEditorModel editor, AnnotationToolbarModel toolbar, Action<byte[]?> complete)
        : base(CreateOptions(editor), new MaskAnnotationView())
    {
        _editor = editor; _toolbar = toolbar; _complete = complete;
        var view = (MaskAnnotationView)Window.Content!;
        view.Editor = editor; view.Toolbar = toolbar;
        view.CancelRequested = Cancel; view.ConfirmRequested = Confirm;

        editor.TextRequested = position =>
        {
            var dialog = new TextInputWindow();
            return dialog.ShowForResultAsync(Window);
        };

        toolbar.SettingsChanged += ApplySettings;
        toolbar.UndoRequested += editor.Undo;
        toolbar.ClearRequested += editor.Clear;
        toolbar.SaveRequested += () => _ = SaveAsync();
        toolbar.CancelRequested += Cancel;
        toolbar.ConfirmRequested += Confirm;
        ApplySettings();
    }

    private static AnnotationEditorModel CreateModel(byte[] png) => new(png);

    private static WindowOptions CreateOptions(AnnotationEditorModel editor)
    {
        var monitor = ScreenGeometry.MonitorUnderCursor();
        var scale = monitor.Scale > 0 ? monitor.Scale : 1.0;
        var maxWidth = Math.Max(560, monitor.WorkArea.Width / scale * 0.92);
        var maxHeight = Math.Max(420, monitor.WorkArea.Height / scale * 0.88);
        var naturalW = Math.Max(1, editor.ImageWidth / scale);
        var naturalH = Math.Max(1, editor.ImageHeight / scale);
        var fit = Math.Min(1, Math.Min((maxWidth - 48) / naturalW, (maxHeight - 170) / naturalH));
        var displayW = naturalW * fit; var displayH = naturalH * fit;
        var width = Math.Clamp(Math.Max(560, displayW + 48), 560, maxWidth);
        var height = Math.Clamp(displayH + 170, 380, maxHeight);
        var x = monitor.WorkArea.X + ((monitor.WorkArea.Width - (width * scale)) / 2);
        var y = monitor.WorkArea.Y + ((monitor.WorkArea.Height - (height * scale)) / 2);
        return new WindowOptions
        {
            Title = Strings.view_mask_annotation_window_screenshot_annotation.CurrentValue,
            Size = new AwAUI.Size((float)width, (float)height),
            Position = new AwAUI.Point((float)x, (float)y),
            StartupLocation = WindowStartupLocation.Manual,
            Decorations = WindowDecorations.None,
            Resizable = false, Topmost = true, ShowInTaskbar = false,
        };
    }

    private void ApplySettings() => _editor.SetTool(_toolbar.CurrentTool, _toolbar.CurrentColor, _toolbar.CurrentThickness);

    private async Task SaveAsync()
    {
        if (_finished || _saving) return;
        _saving = true;
        try
        {
            var path = await ImageSavePicker.PickAndSaveAsync(this, _editor.RenderPng()).ConfigureAwait(true);
            if (path is not null) Finish(null);
        }
        catch (Exception ex)
        {
            if (!_finished) _toolbar.ShowMessage(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, ex.Message));
        }
        finally { _saving = false; }
    }

    private void Confirm()
    {
        if (_finished) return;
        byte[] png;
        try { png = _editor.RenderPng(); } catch { return; }
        Finish(png);
    }

    private void Cancel() => Finish(null);

    private void Finish(byte[]? result)
    {
        if (_finished) return;
        _finished = true;
        _complete(result);
        Close();
    }

    protected override void OnWindowClosed()
    {
        if (!_finished) { _finished = true; _complete(null); }
        _editor.Dispose();
        base.OnWindowClosed();
    }
}
