using AwAUI.UI;
using XTools.Contracts;

namespace Screenshot.Views;

public partial class TextInputView : Component
{
    private readonly Ref<Element> _inputRef = new();
    internal Action<string?>? Complete { get; set; }
    internal string Text { get; set; } = string.Empty;

    protected override void OnMount()
    {
        base.OnMount();
        try { (_inputRef.Current as InputElement)?.Focus(); } catch { }
    }

    internal void SetText(string text) { Text = text; if (IsMounted) Invalidate(); }
    private void OnInput(InputEvent e) => Text = e.Value;
    private void OnConfirmClick(PointerEvent e) => Finish(Text);
    private void OnCancelClick(PointerEvent e) => Finish(null);

    private void OnKeyDown(KeyEvent e)
    {
        if (e.Key == "Enter") { e.PreventDefault(); e.StopPropagation(); Finish(Text); }
        else if (e.Key == "Escape") { e.PreventDefault(); e.StopPropagation(); Finish(null); }
    }

    private void Finish(string? text) => Complete?.Invoke(string.IsNullOrWhiteSpace(text) ? null : text.Trim());
}
