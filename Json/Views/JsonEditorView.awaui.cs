using AwAUI.Platform;
using AwAUI.UI;
using XTools.Contracts;
using Json.Localization;
using Json.Services;

namespace Json.Views;

internal enum JsonStatusTone
{
    Secondary,
    Success,
    Warning,
    Error,
}

/// <summary>
/// JSON 编辑器视图：顶部操作栏、左右编辑/预览区与底部状态栏。
/// 界面树全部定义在 JsonEditorView.awaui，视觉规则集中在 Styles/Json.css。
/// </summary>
public partial class JsonEditorView : Component
{
    private const string SampleText = "{\n  \"name\": \"XTools\",\n  \"items\": [1, 2, 3]\n}";

    private readonly ILayoutContext _context;
    private readonly IPluginLogger _log;
    private readonly JsonTree _tree = new();
    private readonly JsonTreePanel _treePanel;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Ref<Element> _editorRef = new();

    private CancellationTokenSource? _workCts;
    private JsonFormatResult? _preview;
    private JsonError? _currentError;
    private JsonOutputMode _mode = JsonOutputMode.Pretty;
    private EditorPaneMode _paneMode = EditorPaneMode.Text;
    private string _inputText = string.Empty;
    private string _outputText = string.Empty;
    private string? _currentOutput;
    private string _statusText = string.Empty;
    private JsonStatusTone _statusTone = JsonStatusTone.Secondary;
    private string _sizeText = string.Empty;
    private string _outputPlaceholderText = string.Empty;
    private bool _outputPlaceholderVisible;
    private bool _errorPositionVisible;
    private string _errorPositionText = string.Empty;
    private string _rightHeaderText = string.Empty;
    private string _rightSubHeaderText = string.Empty;
    private string _collapseText = string.Empty;
    private long _version;
    private int _inputBytes;
    private bool _manualRequired;
    private bool _treeAvailable = true;
    private bool _canCopy;
    private bool _previewCollapsed;
    private bool _disposed;

    internal JsonEditorView(ILayoutContext context, string initialText)
    {
        ArgumentNullException.ThrowIfNull(context);
        PluginStyles.EnsureRegistered();
        _context = context;
        _log = context.Plugin.Log;
        _treePanel = new JsonTreePanel(_tree);
        _inputText = initialText ?? string.Empty;
        ConfigureInitialState();
        HandleEditorTextChanged();
        ScheduleInitialFocus();
    }

    internal enum EditorPaneMode
    {
        Text,
        Tree,
    }

    public Node RenderNodes() => Build();

    internal Action? RefreshRequested { get; set; }

    internal string InputText
    {
        get => _inputText;
        set => SetInputText(value);
    }

    internal string OutputText => _outputText;

    internal JsonOutputMode Mode => _mode;

    internal EditorPaneMode PaneMode => _paneMode;

    internal bool IsTreeEnabled => _treeAvailable;

    internal bool IsPreviewCollapsed => _previewCollapsed;

    internal bool CanCopy => _canCopy;

    internal string StatusMessage => _statusText;

    internal string SizeMessage => _sizeText;

    internal string ErrorPositionMessage => _errorPositionVisible ? _errorPositionText : string.Empty;

    internal bool ErrorPositionVisible => _errorPositionVisible;

    internal bool OutputPlaceholderVisible => _outputPlaceholderVisible;

    internal bool EditorPlaceholderVisible => _inputText.Length == 0;

    internal bool TreeEmptyVisible => _treePanel.EmptyVisible;

    internal string TreeEmptyMessage => _treePanel.EmptyText;

    internal IReadOnlyList<JsonTreePanel.JsonTreeRowItem> TreeRows => _treePanel.Rows;

    internal JsonError? CurrentError => _currentError;

    internal JsonFormatResult? Preview => _preview;

    internal JsonTree Tree => _tree;

    private string TextViewButtonClass => _paneMode == EditorPaneMode.Text
        ? "json-view-toggle-btn is-active json-text-mode-btn"
        : "json-view-toggle-btn json-text-mode-btn";

    private string TreeViewButtonClass => _paneMode == EditorPaneMode.Tree
        ? "json-view-toggle-btn is-active json-tree-mode-btn"
        : "json-view-toggle-btn json-tree-mode-btn";

    private string LeftCardClass => _previewCollapsed
        ? "json-card json-left-card is-wide"
        : "json-card json-left-card";

    private string StatusClass => _statusTone switch
    {
        JsonStatusTone.Success => "json-status is-success",
        JsonStatusTone.Warning => "json-status is-warning",
        JsonStatusTone.Error => "json-status is-error",
        _ => "json-status",
    };

    private string EditorPlaceholderText =>
        Strings.json_json_editor_view_axaml_070.CurrentValue + SampleText;

    internal void SetInputText(string? value)
    {
        if (_disposed)
        {
            return;
        }

        var text = value ?? string.Empty;
        if (string.Equals(_inputText, text, StringComparison.Ordinal))
        {
            return;
        }

        _inputText = text;
        HandleEditorTextChanged();
    }

    internal void Format() => BeginExplicitMode(JsonOutputMode.Pretty);

    internal void Compress() => BeginExplicitMode(JsonOutputMode.Compact);

    internal void Copy()
    {
        if (_disposed || !_canCopy || string.IsNullOrEmpty(_currentOutput))
        {
            return;
        }

        _context.Close(new CommandAction.CopyText(_currentOutput));
    }

    internal void Clear()
    {
        if (_disposed)
        {
            return;
        }

        _mode = JsonOutputMode.Pretty;
        _paneMode = EditorPaneMode.Text;
        _previewCollapsed = false;
        _manualRequired = false;
        _inputText = string.Empty;
        HandleEditorTextChanged();
        SetTreeEnabled(true);
        SetPaneMode(EditorPaneMode.Text);
        RequestRender();
        FocusEditor();
    }

    internal void SetTextView()
    {
        if (_disposed)
        {
            return;
        }

        ExpandPreview();
        SetPaneMode(EditorPaneMode.Text);
    }

    internal void SetTreeView()
    {
        if (_disposed || !_treeAvailable)
        {
            return;
        }

        ExpandPreview();
        SetPaneMode(EditorPaneMode.Tree);
    }

    internal void ToggleCollapse()
    {
        if (_disposed)
        {
            return;
        }

        _previewCollapsed = !_previewCollapsed;
        RequestRender();
    }

    internal void JumpToError()
    {
        if (_disposed || _currentError is not { HasLocation: true } error)
        {
            return;
        }

        var length = _inputText.Length;
        var offset = Math.Clamp(error.Offset, 0, length);
        var editor = FindEditor();
        if (editor is null)
        {
            return;
        }

        try
        {
            editor.Focus();
            var end = offset < length && !error.IsAtEnd ? Math.Min(offset + 1, length) : offset;
            editor.SetSelectionRange(offset, end);
        }
        catch
        {
        }
    }

    internal void ToggleTreeRow(JsonTreePanel.JsonTreeRowItem row)
    {
        if (_disposed)
        {
            return;
        }

        _treePanel.Toggle(row);
        RequestRender();
    }

    internal void LoadMoreTreeRow(JsonTreePanel.JsonTreeRowItem row)
    {
        if (_disposed)
        {
            return;
        }

        _treePanel.LoadMore(row);
        RequestRender();
    }

    internal void DisposeView()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        InvalidateWork();
        ClearPreview();
        _treePanel.Reset();
        _tree.Detach();
        _lifetime.Dispose();
        RefreshRequested = null;
    }

    private void ConfigureInitialState()
    {
        _sizeText = Strings.json_json_editor_view_axaml_066.CurrentValue;
        _statusText = string.Empty;
        _statusTone = JsonStatusTone.Secondary;
        _outputPlaceholderText = Strings.json_json_editor_view_axaml_029.CurrentValue;
        _outputPlaceholderVisible = true;
        _canCopy = false;
        _errorPositionVisible = false;
        _errorPositionText = string.Empty;
        _rightHeaderText = Strings.json_json_editor_view_axaml_068.CurrentValue;
        _rightSubHeaderText = Strings.json_json_editor_view_axaml_067.CurrentValue;
        _collapseText = Strings.json_json_editor_view_axaml_065.CurrentValue;
    }

    private void RequestRender()
    {
        if (!_disposed)
        {
            RefreshRequested?.Invoke();
        }
    }

    private void OnEditorInput(InputEvent e)
    {
        if (_disposed)
        {
            return;
        }

        SetInputText(e.Value);
    }

    private void OnOutputInput(InputEvent e)
    {
        // Read-only output; keep handler empty so TextArea's standard event contract is satisfied.
    }

    private void OnFormatClick(PointerEvent e) => Format();

    private void OnCompressClick(PointerEvent e) => Compress();

    private void OnCopyClick(PointerEvent e) => Copy();

    private void OnClearClick(PointerEvent e) => Clear();

    private void OnSampleClick(PointerEvent e)
    {
        if (_disposed || _inputText.Length != 0) return;
        SetInputText(SampleText);
        FocusEditor();
    }

    private void OnTextViewClick(PointerEvent e) => SetTextView();

    private void OnTreeViewClick(PointerEvent e) => SetTreeView();

    private void OnCollapseClick(PointerEvent e) => ToggleCollapse();

    private void OnErrorPositionClick(PointerEvent e) => JumpToError();

    private void OnTreeToggleClick(JsonTreePanel.JsonTreeRowItem row, PointerEvent e) =>
        ToggleTreeRow(row);

    private void OnLoadMoreClick(JsonTreePanel.JsonTreeRowItem row, PointerEvent e) =>
        LoadMoreTreeRow(row);

    private void OnRootKeyDown(KeyEvent e)
    {
        if (_disposed || e.IsComposing || e.Key != "Enter")
        {
            return;
        }

        var modifiers = e.Modifiers;
        if ((modifiers & KeyModifiers.Control) == 0 || (modifiers & KeyModifiers.Alt) != 0)
        {
            return;
        }

        e.PreventDefault();
        e.StopPropagation();
        BeginExplicitMode((modifiers & KeyModifiers.Shift) != 0
            ? JsonOutputMode.Compact
            : JsonOutputMode.Pretty);
    }

    private void HandleEditorTextChanged()
    {
        if (_disposed)
        {
            return;
        }

        var metrics = JsonFormatter.MeasureInput(_inputText);
        _inputBytes = metrics.Utf8Bytes;
        UpdateSizeText(metrics);

        var version = InvalidateWork();
        ClearPreview();
        DismissError();
        _manualRequired = false;

        if (metrics.ExceedsMax)
        {
            SetTreeEnabled(false);
            SetStatus(
                Strings.json_json_editor_view_axaml_064.CurrentValue,
                JsonStatusTone.Error);
            ShowOutputMessage(Strings.json_json_editor_view_axaml_063.CurrentValue);
            _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_062.CurrentValue);
            RequestRender();
            return;
        }

        if (metrics.IsBlank)
        {
            SetTreeEnabled(true);
            ShowEmptyState();
            RequestRender();
            return;
        }

        if (metrics.ExceedsManualThreshold)
        {
            _manualRequired = true;
            SetTreeEnabled(false);
            SetStatus(
                Strings.json_json_editor_view_axaml_061.CurrentValue,
                JsonStatusTone.Warning);
            ShowOutputMessage(Strings.json_json_editor_view_axaml_060.CurrentValue);
            _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_059.CurrentValue);
            RequestRender();
            return;
        }

        SetTreeEnabled(true);
        SetStatus(
            Strings.json_json_editor_view_axaml_058.CurrentValue,
            JsonStatusTone.Secondary);
        ShowOutputMessage(null);
        _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_057.CurrentValue);
        StartWork(version, _inputText, _mode, delayMilliseconds: 180);
        RequestRender();
    }

    private void BeginExplicitMode(JsonOutputMode mode)
    {
        if (_disposed)
        {
            return;
        }

        _mode = mode;
        ExpandPreview();
        SetPaneMode(EditorPaneMode.Text);

        var metrics = JsonFormatter.MeasureInput(_inputText);
        _inputBytes = metrics.Utf8Bytes;
        UpdateSizeText(metrics);

        var version = InvalidateWork();
        ClearPreview();
        DismissError();

        if (metrics.ExceedsMax)
        {
            _manualRequired = false;
            SetTreeEnabled(false);
            SetStatus(
                Strings.json_json_editor_view_axaml_056.CurrentValue,
                JsonStatusTone.Error);
            ShowOutputMessage(Strings.json_json_editor_view_axaml_055.CurrentValue);
            _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_054.CurrentValue);
            RequestRender();
            return;
        }

        if (metrics.IsBlank)
        {
            _manualRequired = false;
            SetTreeEnabled(true);
            ShowEmptyState();
            RequestRender();
            return;
        }

        _manualRequired = metrics.ExceedsManualThreshold;
        SetTreeEnabled(!_manualRequired);
        if (_manualRequired)
        {
            _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_053.CurrentValue);
        }

        SetStatus(
            mode == JsonOutputMode.Pretty
                ? Strings.json_json_editor_view_axaml_052.CurrentValue
                : Strings.json_json_editor_view_axaml_051.CurrentValue,
            JsonStatusTone.Secondary);
        ShowOutputMessage(null);
        StartWork(version, _inputText, mode, delayMilliseconds: 0);
        RequestRender();
    }

    private void ExpandPreview()
    {
        if (!_previewCollapsed)
        {
            return;
        }

        _previewCollapsed = false;
    }

    private void SetPaneMode(EditorPaneMode mode)
    {
        if (mode == EditorPaneMode.Tree && !_treeAvailable)
        {
            mode = EditorPaneMode.Text;
        }

        _paneMode = mode;
        var tree = mode == EditorPaneMode.Tree;
        _rightHeaderText = tree
            ? Strings.json_json_editor_view_axaml_050.CurrentValue
            : Strings.json_json_editor_view_axaml_049.CurrentValue;
        _rightSubHeaderText = Strings.json_json_editor_view_axaml_048.CurrentValue;

        if (tree && _tree.IsAttached)
        {
            _treePanel.RenderTree();
        }

        RequestRender();
    }

    private void SetTreeEnabled(bool enabled)
    {
        _treeAvailable = enabled;
        if (!enabled && _paneMode == EditorPaneMode.Tree)
        {
            _paneMode = EditorPaneMode.Text;
            _rightHeaderText = Strings.json_json_editor_view_axaml_045.CurrentValue;
            _rightSubHeaderText = Strings.json_json_editor_view_axaml_044.CurrentValue;
        }
    }

    private long InvalidateWork()
    {
        _version++;
        var cancellation = _workCts;
        _workCts = null;
        if (cancellation is not null)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            cancellation.Dispose();
        }

        return _version;
    }

    private void StartWork(long version, string text, JsonOutputMode mode, int delayMilliseconds)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _workCts = cancellation;
        _ = RunWorkAsync(version, text, mode, delayMilliseconds, cancellation);
    }

    private async Task RunWorkAsync(
        long version,
        string text,
        JsonOutputMode mode,
        int delayMilliseconds,
        CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
        JsonFormatResult? result = null;
        try
        {
            if (delayMilliseconds > 0)
            {
                await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            result = await Task
                .Run(() => JsonFormatter.Format(text, mode, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                result.Dispose();
                return;
            }

            var completed = result;
            result = null;
            try
            {
                _context.Dispatcher.Post(() => ApplyResult(version, completed));
            }
            catch
            {
                completed.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn("JSON 处理失败：" + ex.GetType().Name);
            if (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    _context.Dispatcher.Post(() => ApplyFailure(version));
                }
                catch
                {
                }
            }
        }
        finally
        {
            result?.Dispose();
            if (ReferenceEquals(_workCts, cancellation))
            {
                _workCts = null;
                cancellation.Dispose();
            }
        }
    }

    private void ApplyResult(long version, JsonFormatResult result)
    {
        if (_disposed || version != _version)
        {
            result.Dispose();
            return;
        }

        if (!_context.Dispatcher.CheckAccess())
        {
            _context.Dispatcher.Post(() => ApplyResult(version, result));
            return;
        }

        if (_preview is not null)
        {
            ClearPreview();
        }

        _preview = result;
        DismissError();

        if (result.Kind == JsonResultKind.Success)
        {
            _currentOutput = result.Output ?? string.Empty;
            _outputText = _currentOutput;
            _canCopy = _outputText.Length > 0;
            _outputPlaceholderVisible = false;
            if (_treeAvailable && result.Document is not null)
            {
                _tree.Attach(result.Document);
            }
            else
            {
                _tree.Detach();
                result.ReleaseDocument();
            }

            var status = _mode == JsonOutputMode.Pretty
                ? Strings.json_json_editor_view_axaml_043.CurrentValue
                : Strings.json_json_editor_view_axaml_042.CurrentValue;
            if (_manualRequired)
            {
                status += Strings.json_json_editor_view_axaml_041.CurrentValue;
            }

            SetStatus(status, JsonStatusTone.Success);
            ShowOutputMessage(null);
            if (_paneMode == EditorPaneMode.Tree)
            {
                if (_treeAvailable)
                {
                    _treePanel.RenderTree();
                }
                else
                {
                    _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_040.CurrentValue);
                }
            }

            RequestRender();
            return;
        }

        if (result.Kind == JsonResultKind.Error)
        {
            var error = result.Error ?? new JsonError
            {
                Kind = JsonErrorKind.Syntax,
                Message = Strings.json_json_editor_view_axaml_039.CurrentValue,
            };

            _currentOutput = null;
            _outputText = string.Empty;
            _canCopy = false;
            _tree.Detach();

            if (error.Kind == JsonErrorKind.OutputTooLarge)
            {
                SetStatus(error.Message, JsonStatusTone.Warning);
                ShowOutputMessage(error.Message + Strings.json_json_editor_view_axaml_038.CurrentValue);
                _treePanel.ShowMessage(error.Message);
                RequestRender();
                return;
            }

            _currentError = error;
            var location = error.HasLocation
                ? string.Format(Strings.json_json_editor_view_axaml_037.CurrentValue, error.Line, error.Column)
                : string.Empty;
            SetStatus(
                string.Format(Strings.json_json_editor_view_axaml_036.CurrentValue, error.Message),
                JsonStatusTone.Error);
            if (error.HasLocation)
            {
                _errorPositionText = location;
                _errorPositionVisible = true;
            }

            ShowOutputMessage(
                string.Format(Strings.json_json_editor_view_axaml_035.CurrentValue, error.Message) +
                (error.HasLocation
                    ? string.Format(Strings.json_json_editor_view_axaml_034.CurrentValue, location)
                    : string.Empty));
            _treePanel.ShowMessage(
                string.Format(Strings.json_json_editor_view_axaml_033.CurrentValue, error.Message) +
                (error.HasLocation ? $"\n{location}" : string.Empty));
            RequestRender();
            return;
        }

        ShowEmptyState();
        RequestRender();
    }

    private void ApplyFailure(long version)
    {
        if (_disposed || version != _version)
        {
            return;
        }

        ClearPreview();
        DismissError();
        _currentOutput = null;
        _outputText = string.Empty;
        _canCopy = false;
        _tree.Detach();
        SetStatus(
            Strings.json_json_editor_view_axaml_032.CurrentValue,
            JsonStatusTone.Error);
        ShowOutputMessage(Strings.json_json_editor_view_axaml_031.CurrentValue);
        _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_030.CurrentValue);
        RequestRender();
    }

    private void ClearPreview()
    {
        _treePanel.Reset();
        _tree.Detach();
        var previous = _preview;
        _preview = null;
        previous?.Dispose();
        _currentOutput = null;
        _outputText = string.Empty;
        _canCopy = false;
    }

    private void DismissError()
    {
        _currentError = null;
        _errorPositionVisible = false;
        _errorPositionText = string.Empty;
    }

    private void ShowEmptyState()
    {
        _currentOutput = null;
        _outputText = string.Empty;
        _canCopy = false;
        ShowOutputMessage(Strings.json_json_editor_view_axaml_029.CurrentValue);
        _treePanel.Reset();
        _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_028.CurrentValue);
        SetStatus(string.Empty, JsonStatusTone.Secondary);
    }

    private void ShowOutputMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            _outputPlaceholderText = string.Empty;
            _outputPlaceholderVisible = false;
            return;
        }

        _outputPlaceholderText = message;
        _outputPlaceholderVisible = true;
    }

    private void UpdateSizeText(JsonInputMetrics metrics)
    {
        _sizeText = metrics.ExactBytes
            ? string.Format(Strings.json_json_editor_view_axaml_027.CurrentValue, metrics.Utf8Bytes)
            : Strings.json_json_editor_view_axaml_026.CurrentValue;
    }

    private void SetStatus(string message, JsonStatusTone tone)
    {
        _statusText = message;
        _statusTone = tone;
        RequestRender();
    }

    private void ScheduleInitialFocus()
    {
        _context.Dispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            FocusEditor();
            _context.Dispatcher.Post(() =>
            {
                if (!_disposed)
                {
                    FocusEditor();
                }
            });
        });
    }

    private void FocusEditor()
    {
        try
        {
            FindEditor()?.Focus();
        }
        catch
        {
        }
    }

    private InputElement? FindEditor()
    {
        if (_editorRef.Current is InputElement input)
        {
            return input;
        }

        return FindDescendantInput(_editorRef.Current);
    }

    private static InputElement? FindDescendantInput(Element? element)
    {
        if (element is null)
        {
            return null;
        }

        foreach (var child in element.Children)
        {
            if (child is InputElement input)
            {
                return input;
            }

            if (FindDescendantInput(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
