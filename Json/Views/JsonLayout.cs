using Avalonia.Controls;
using XTools.Contracts;
using Json.Services;

namespace Json.Views;

/// <summary>“编辑 JSON”界面命令的布局适配器。</summary>
internal sealed class JsonLayout : ILayout
{
    private readonly JsonEditorView _view;
    private bool _disposed;

    internal JsonLayout(ILayoutContext context, LauncherInput input)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        _view = new JsonEditorView(context, JsonInput.GetInitialText(input));
    }

    /// <inheritdoc />
    public Control Root => _view;

    /// <inheritdoc />
    public string? SearchBoxPlaceholder => null;

    /// <inheritdoc />
    public void OnSearchTextChanged(string text)
    {
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _view.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
