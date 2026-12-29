using AwAUI.UI;
using XTools.Contracts;

namespace XTools.Plugins.Shared;

/// <summary>
/// The launcher checks Root before mounting. Reuse that tree for the first frame only,
/// then let each host render sample current state, including theme changes.
/// </summary>
internal abstract class PluginLayout : ILayout
{
    private Node? _pendingRoot;
    private bool _disposed;

    public Node Root => _pendingRoot ??= RenderNodes();
    public Node BuildNode()
    {
        var root = _pendingRoot;
        _pendingRoot = null;
        return root ?? RenderNodes();
    }

    protected abstract Node RenderNodes();
    public virtual string? SearchBoxPlaceholder => null;
    public virtual void OnSearchTextChanged(string text) { }
    public event Action? LayoutInvalidated;

    protected void RaiseInvalidated()
    {
        _pendingRoot = null;
        LayoutInvalidated?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            LayoutInvalidated = null;
            _pendingRoot = null;
            DisposeView();
        }
        return ValueTask.CompletedTask;
    }

    protected abstract void DisposeView();
}
