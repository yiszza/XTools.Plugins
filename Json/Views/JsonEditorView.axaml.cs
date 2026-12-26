using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using XTools.Contracts;
using Json.Services;
using Json.Localization;

namespace Json.Views;

/// <summary>
/// JSON 编辑器视图：顶部操作栏、左右等宽编辑/预览区与底部状态栏。
/// 文本输入变化后立即清空旧预览并取消旧任务，180 ms 防抖后在后台校验并生成结果，
/// 仅由最新版本通过调度器应用；树与文本共享同一份解析文档。
/// </summary>
public partial class JsonEditorView : UserControl, IDisposable
{
    private const string SampleText = "{\n  \"name\": \"XTools\",\n  \"items\": [1, 2, 3]\n}";

    private readonly ILayoutContext _context;
    private readonly IPluginLogger _log;
    private readonly JsonPalette _palette;
    private readonly JsonTree _tree = new();
    private readonly JsonTreePanel _treePanel;
    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _workCts;
    private JsonFormatResult? _preview;
    private JsonError? _currentError;
    private JsonOutputMode _mode = JsonOutputMode.Pretty;
    private EditorPaneMode _paneMode = EditorPaneMode.Text;
    private string? _currentOutput;
    private long _version;
    private int _inputBytes;
    private bool _manualRequired;
    private bool _treeAvailable = true;
    private bool _previewCollapsed;
    private bool _disposed;

    /// <summary>供 XAML 运行时加载器与设计器使用的无参构造函数。</summary>
    public JsonEditorView()
        : this(new EmptyLayoutContext(), string.Empty)
    {
    }

    /// <summary>创建编辑器视图；<paramref name="initialText"/> 为命令输入提取出的初始原文。</summary>
    internal JsonEditorView(ILayoutContext context, string initialText)
    {
        _context = context;
        _log = context.Plugin.Log;
        _palette = new JsonPalette();

        InitializeComponent();

        _treePanel = new JsonTreePanel(_tree, TreeRows, TreeScroll, TreeEmptyText);
        ConfigureInitialState();
        HookEvents();

        EditorBox.Text = initialText;
        HandleEditorTextChanged();
    }

    internal enum EditorPaneMode
    {
        Text,
        Tree,
    }

    internal TextBox EditorControl => EditorBox;

    internal TextBox OutputControl => OutputBox;

    internal Button FormatControl => FormatButton;

    internal Button CompressControl => CompressButton;

    internal Button CopyControl => CopyButton;

    internal Button ClearControl => ClearButton;

    internal Button TextModeControl => TextViewButton;

    internal Button TreeModeControl => TreeViewButton;

    internal Button CollapseControl => CollapseButton;

    internal Button ErrorPositionControl => ErrorPositionButton;

    internal JsonOutputMode Mode => _mode;

    internal EditorPaneMode PaneMode => _paneMode;

    internal bool IsTreeEnabled => _treeAvailable;

    internal bool IsPreviewCollapsed => _previewCollapsed;

    internal bool CanCopy => CopyButton.IsEnabled;

    internal string OutputText => OutputBox.Text ?? string.Empty;

    internal string StatusMessage => StatusText.Text ?? string.Empty;

    internal string SizeMessage => SizeText.Text ?? string.Empty;

    internal string ErrorPositionMessage => ErrorPositionButton.IsVisible
        ? ErrorPositionButton.Content?.ToString() ?? string.Empty
        : string.Empty;

    internal JsonError? CurrentError => _currentError;

    internal JsonFormatResult? Preview => _preview;

    internal JsonTree Tree => _tree;

    internal Control RightPaneControl => RightCard;

    internal Panel TreeRowsControl => TreeRows;

    internal TextBlock OutputPlaceholderControl => OutputPlaceholder;

    internal TextBlock EditorPlaceholderControl => EditorPlaceholder;

    internal TextBlock TreeEmptyControl => TreeEmptyText;

    /// <summary>释放全部事件订阅、后台任务与解析文档；布局关闭时同步调用。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        InvalidateWork();
        ClearPreview();
        UnhookEvents();
        DetachPreviewControls();

        _lifetime.Dispose();
        _treePanel.Reset();
        _tree.Detach();
        Content = null;
    }

    private void ConfigureInitialState()
    {
        StatusText.Foreground = _palette.SecondaryText;
        ErrorPositionButton.Foreground = _palette.AccentText;
        FormatButton.Content = Strings.json_json_editor_view_axaml_092.CurrentValue;
        AutomationProperties.SetName(FormatButton, Strings.json_json_editor_view_axaml_091.CurrentValue);
        ToolTip.SetTip(FormatButton, Strings.json_json_editor_view_axaml_090.CurrentValue);
        CompressButton.Content = Strings.json_json_editor_view_axaml_089.CurrentValue;
        AutomationProperties.SetName(CompressButton, Strings.json_json_editor_view_axaml_088.CurrentValue);
        ToolTip.SetTip(CompressButton, Strings.json_json_editor_view_axaml_087.CurrentValue);
        AutomationProperties.SetName(CopyButton, Strings.json_json_editor_view_axaml_086.CurrentValue);
        ToolTip.SetTip(CopyButton, Strings.json_json_editor_view_axaml_085.CurrentValue);
        AutomationProperties.SetName(ClearButton, Strings.json_json_editor_view_axaml_084.CurrentValue);
        ToolTip.SetTip(ClearButton, Strings.json_json_editor_view_axaml_083.CurrentValue);
        TextViewButton.Content = Strings.json_json_editor_view_axaml_082.CurrentValue;
        AutomationProperties.SetName(TextViewButton, Strings.json_json_editor_view_axaml_081.CurrentValue);
        TreeViewButton.Content = Strings.json_json_editor_view_axaml_080.CurrentValue;
        AutomationProperties.SetName(TreeViewButton, Strings.json_json_editor_view_axaml_079.CurrentValue);
        AutomationProperties.SetName(CollapseButton, Strings.json_json_editor_view_axaml_078.CurrentValue);
        ToolTip.SetTip(CollapseButton, Strings.json_json_editor_view_axaml_077.CurrentValue);
        EditorTitleText.Text = Strings.json_json_editor_view_axaml_076.CurrentValue;
        EditorHintText.Text = Strings.json_json_editor_view_axaml_075.CurrentValue;
        AutomationProperties.SetName(EditorBox, Strings.json_json_editor_view_axaml_074.CurrentValue);
        AutomationProperties.SetName(OutputBox, Strings.json_json_editor_view_axaml_073.CurrentValue);
        AutomationProperties.SetName(ErrorPositionButton, Strings.json_json_editor_view_axaml_072.CurrentValue);
        ToolTip.SetTip(ErrorPositionButton, Strings.json_json_editor_view_axaml_071.CurrentValue);
        EditorPlaceholder.Text = Strings.json_json_editor_view_axaml_070.CurrentValue + SampleText;
        EditorPlaceholder.IsVisible = true;
        OutputPlaceholder.Text = Strings.json_json_editor_view_axaml_069.CurrentValue + SampleText;
        OutputPlaceholder.IsVisible = true;
        OutputBox.Text = string.Empty;
        CopyButton.IsEnabled = false;
        ErrorPositionButton.IsVisible = false;
        TreeEmptyText.IsVisible = false;
        TreeScroll.IsVisible = true;
        OutputHost.IsVisible = true;
        TreeHost.IsVisible = false;
        RightHeaderText.Text = Strings.json_json_editor_view_axaml_068.CurrentValue;
        RightSubHeaderText.Text = Strings.json_json_editor_view_axaml_067.CurrentValue;
        SizeText.Text = Strings.json_json_editor_view_axaml_066.CurrentValue;
        CollapseButton.Content = Strings.json_json_editor_view_axaml_065.CurrentValue;
    }

    private void HookEvents()
    {
        EditorBox.PropertyChanged += OnEditorPropertyChanged;
        FormatButton.Click += OnFormatClick;
        CompressButton.Click += OnCompressClick;
        CopyButton.Click += OnCopyClick;
        ClearButton.Click += OnClearClick;
        TextViewButton.Click += OnTextViewClick;
        TreeViewButton.Click += OnTreeViewClick;
        CollapseButton.Click += OnCollapseClick;
        ErrorPositionButton.Click += OnErrorPositionClick;
        AttachedToVisualTree += OnAttachedToVisualTree;
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    private void UnhookEvents()
    {
        EditorBox.PropertyChanged -= OnEditorPropertyChanged;
        FormatButton.Click -= OnFormatClick;
        CompressButton.Click -= OnCompressClick;
        CopyButton.Click -= OnCopyClick;
        ClearButton.Click -= OnClearClick;
        TextViewButton.Click -= OnTextViewClick;
        TreeViewButton.Click -= OnTreeViewClick;
        CollapseButton.Click -= OnCollapseClick;
        ErrorPositionButton.Click -= OnErrorPositionClick;
        AttachedToVisualTree -= OnAttachedToVisualTree;
        RemoveHandler(KeyDownEvent, OnKeyDown);
    }

    private void DetachPreviewControls()
    {
        TreeRows.Children.Clear();
        _treePanel.Reset();
        OutputBox.Text = string.Empty;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        // 宿主挂载后会异步把焦点还给搜索框；连续两次投递确保最终焦点落在左侧编辑框。
        EditorBox.Focus();
        _context.Dispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            _context.Dispatcher.Post(() =>
            {
                if (!_disposed)
                {
                    EditorBox.Focus();
                }
            });
        });
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty)
        {
            HandleEditorTextChanged();
        }
    }

    private void HandleEditorTextChanged()
    {
        if (_disposed)
        {
            return;
        }

        var text = EditorBox.Text ?? string.Empty;
        EditorPlaceholder.IsVisible = text.Length == 0;
        var metrics = JsonFormatter.MeasureInput(text);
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
                _palette.Error);
            ShowOutputMessage(Strings.json_json_editor_view_axaml_063.CurrentValue);
            _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_062.CurrentValue);
            return;
        }

        if (metrics.IsBlank)
        {
            SetTreeEnabled(true);
            ShowEmptyState();
            return;
        }

        if (metrics.ExceedsManualThreshold)
        {
            _manualRequired = true;
            SetTreeEnabled(false);
            SetStatus(
                Strings.json_json_editor_view_axaml_061.CurrentValue,
                _palette.Warning);
            ShowOutputMessage(Strings.json_json_editor_view_axaml_060.CurrentValue);
            _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_059.CurrentValue);
            return;
        }

        SetTreeEnabled(true);
        SetStatus(Strings.json_json_editor_view_axaml_058.CurrentValue, _palette.SecondaryText);
        ShowOutputMessage(null);
        _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_057.CurrentValue);
        StartWork(version, text, _mode, delayMilliseconds: 180);
    }

    private void OnFormatClick(object? sender, RoutedEventArgs e) => BeginExplicitMode(JsonOutputMode.Pretty);

    private void OnCompressClick(object? sender, RoutedEventArgs e) => BeginExplicitMode(JsonOutputMode.Compact);

    private void BeginExplicitMode(JsonOutputMode mode)
    {
        if (_disposed)
        {
            return;
        }

        _mode = mode;
        ExpandPreview();
        SetPaneMode(EditorPaneMode.Text);
        var text = EditorBox.Text ?? string.Empty;
        EditorPlaceholder.IsVisible = text.Length == 0;
        var metrics = JsonFormatter.MeasureInput(text);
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
                _palette.Error);
            ShowOutputMessage(Strings.json_json_editor_view_axaml_055.CurrentValue);
            _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_054.CurrentValue);
            return;
        }

        if (metrics.IsBlank)
        {
            _manualRequired = false;
            SetTreeEnabled(true);
            ShowEmptyState();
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
            _palette.SecondaryText);
        ShowOutputMessage(null);
        StartWork(version, text, mode, delayMilliseconds: 0);
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || !CopyButton.IsEnabled || string.IsNullOrEmpty(_currentOutput))
        {
            return;
        }

        _context.Close(new CommandAction.CopyText(_currentOutput));
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _mode = JsonOutputMode.Pretty;
        _paneMode = EditorPaneMode.Text;
        _previewCollapsed = false;
        _manualRequired = false;

        var wasEmpty = string.IsNullOrEmpty(EditorBox.Text);
        EditorBox.Text = string.Empty;
        if (wasEmpty)
        {
            HandleEditorTextChanged();
        }

        SetTreeEnabled(true);
        SetPaneMode(EditorPaneMode.Text);
        ApplyPreviewLayout();
        EditorPlaceholder.IsVisible = true;
        EditorBox.Focus();
    }

    private void OnTextViewClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ExpandPreview();
        SetPaneMode(EditorPaneMode.Text);
    }

    private void OnTreeViewClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || !_treeAvailable)
        {
            return;
        }

        ExpandPreview();
        SetPaneMode(EditorPaneMode.Tree);
    }

    private void OnCollapseClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _previewCollapsed = !_previewCollapsed;
        ApplyPreviewLayout();
    }

    private void OnErrorPositionClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || _currentError is not { HasLocation: true } error)
        {
            return;
        }

        var length = EditorBox.Text?.Length ?? 0;
        var offset = Math.Clamp(error.Offset, 0, length);
        EditorBox.Focus();
        EditorBox.CaretIndex = offset;
        if (offset < length && !error.IsAtEnd)
        {
            EditorBox.SelectionStart = offset;
            EditorBox.SelectionEnd = Math.Min(offset + 1, length);
        }
        else
        {
            EditorBox.SelectionStart = offset;
            EditorBox.SelectionEnd = offset;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_disposed || e.Key != Key.Enter)
        {
            return;
        }

        var modifiers = e.KeyModifiers;
        if ((modifiers & KeyModifiers.Control) == 0 || (modifiers & KeyModifiers.Alt) != 0)
        {
            return;
        }

        e.Handled = true;
        BeginExplicitMode((modifiers & KeyModifiers.Shift) != 0
            ? JsonOutputMode.Compact
            : JsonOutputMode.Pretty);
    }

    private void SetPaneMode(EditorPaneMode mode)
    {
        if (mode == EditorPaneMode.Tree && !_treeAvailable)
        {
            mode = EditorPaneMode.Text;
        }

        _paneMode = mode;
        var tree = mode == EditorPaneMode.Tree;
        OutputHost.IsVisible = !tree;
        TreeHost.IsVisible = tree;
        SetToggleActive(TextViewButton, !tree);
        SetToggleActive(TreeViewButton, tree);
        RightHeaderText.Text = tree ? Strings.json_json_editor_view_axaml_050.CurrentValue : Strings.json_json_editor_view_axaml_049.CurrentValue;
        RightSubHeaderText.Text = Strings.json_json_editor_view_axaml_048.CurrentValue;

        if (tree && _tree.IsAttached)
        {
            _treePanel.RenderTree();
        }
    }

    private static void SetToggleActive(Button button, bool active)
    {
        if (active)
        {
            if (!button.Classes.Contains("active"))
            {
                button.Classes.Add("active");
            }
        }
        else
        {
            button.Classes.Remove("active");
        }
    }

    private void ExpandPreview()
    {
        if (!_previewCollapsed)
        {
            return;
        }

        _previewCollapsed = false;
        ApplyPreviewLayout();
    }

    private void ApplyPreviewLayout()
    {
        if (_previewCollapsed)
        {
            RightCard.IsVisible = false;
            ContentGrid.ColumnDefinitions[1].Width = new GridLength(0);
            LeftCard.Margin = new Thickness(0);
            CollapseButton.Content = Strings.json_json_editor_view_axaml_047.CurrentValue;
        }
        else
        {
            RightCard.IsVisible = true;
            ContentGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            LeftCard.Margin = new Thickness(0, 0, 5, 0);
            CollapseButton.Content = Strings.json_json_editor_view_axaml_046.CurrentValue;
        }
    }

    private void SetTreeEnabled(bool enabled)
    {
        _treeAvailable = enabled;
        TreeViewButton.IsEnabled = enabled;
        if (!enabled && _paneMode == EditorPaneMode.Tree)
        {
            _paneMode = EditorPaneMode.Text;
            OutputHost.IsVisible = true;
            TreeHost.IsVisible = false;
            SetToggleActive(TextViewButton, true);
            SetToggleActive(TreeViewButton, false);
            RightHeaderText.Text = Strings.json_json_editor_view_axaml_045.CurrentValue;
            RightSubHeaderText.Text = Strings.json_json_editor_view_axaml_044.CurrentValue;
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
        _ = RunWorkAsync(version, text, mode, delayMilliseconds, cancellation.Token);
    }

    private async Task RunWorkAsync(
        long version,
        string text,
        JsonOutputMode mode,
        int delayMilliseconds,
        CancellationToken cancellationToken)
    {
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
            OutputBox.Text = _currentOutput;
            CopyButton.IsEnabled = _currentOutput.Length > 0;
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

            SetStatus(status, _palette.Success);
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
            OutputBox.Text = string.Empty;
            CopyButton.IsEnabled = false;
            _tree.Detach();

            if (error.Kind == JsonErrorKind.OutputTooLarge)
            {
                SetStatus(error.Message, _palette.Warning);
                ShowOutputMessage(error.Message + Strings.json_json_editor_view_axaml_038.CurrentValue);
                _treePanel.ShowMessage(error.Message);
                return;
            }

            _currentError = error;
            var location = error.HasLocation
                ? string.Format(Strings.json_json_editor_view_axaml_037.CurrentValue, error.Line, error.Column)
                : string.Empty;
            SetStatus(string.Format(Strings.json_json_editor_view_axaml_036.CurrentValue, error.Message), _palette.Error);
            if (error.HasLocation)
            {
                ErrorPositionButton.Content = location;
                ErrorPositionButton.IsVisible = true;
            }

            ShowOutputMessage(
                string.Format(Strings.json_json_editor_view_axaml_035.CurrentValue, error.Message) +
                (error.HasLocation
                    ? string.Format(Strings.json_json_editor_view_axaml_034.CurrentValue, location)
                    : string.Empty));
            _treePanel.ShowMessage(
                string.Format(Strings.json_json_editor_view_axaml_033.CurrentValue, error.Message) +
                (error.HasLocation ? $"\n{location}" : string.Empty));
            return;
        }

        ShowEmptyState();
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
        OutputBox.Text = string.Empty;
        CopyButton.IsEnabled = false;
        _tree.Detach();
        SetStatus(Strings.json_json_editor_view_axaml_032.CurrentValue, _palette.Error);
        ShowOutputMessage(Strings.json_json_editor_view_axaml_031.CurrentValue);
        _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_030.CurrentValue);
    }

    private void ClearPreview()
    {
        // 先清空树行并解绑树，再释放本次预览持有的解析文档。
        _treePanel.Reset();
        _tree.Detach();
        var previous = _preview;
        _preview = null;
        previous?.Dispose();
        _currentOutput = null;
        OutputBox.Text = string.Empty;
        CopyButton.IsEnabled = false;
    }

    private void DismissError()
    {
        _currentError = null;
        ErrorPositionButton.IsVisible = false;
        ErrorPositionButton.Content = string.Empty;
    }

    private void ShowEmptyState()
    {
        _currentOutput = null;
        CopyButton.IsEnabled = false;
        OutputBox.Text = string.Empty;
        ShowOutputMessage(
            Strings.json_json_editor_view_axaml_029.CurrentValue + SampleText);
        _treePanel.Reset();
        _treePanel.ShowMessage(Strings.json_json_editor_view_axaml_028.CurrentValue);
        SetStatus(string.Empty, _palette.SecondaryText);
    }

    private void ShowOutputMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            OutputPlaceholder.Text = string.Empty;
            OutputPlaceholder.IsVisible = false;
            return;
        }

        OutputPlaceholder.Text = message;
        OutputPlaceholder.IsVisible = true;
    }

    private void UpdateSizeText(JsonInputMetrics metrics)
    {
        SizeText.Text = metrics.ExactBytes
            ? string.Format(Strings.json_json_editor_view_axaml_027.CurrentValue, metrics.Utf8Bytes)
            : Strings.json_json_editor_view_axaml_026.CurrentValue;
    }

    private void SetStatus(string message, IBrush brush)
    {
        StatusText.Text = message;
        StatusText.Foreground = brush;
    }

    /// <summary>仅供 XAML 运行时加载器/设计器实例化空编辑器，不连接宿主服务。</summary>
    private sealed class EmptyLayoutContext :
        ILayoutContext,
        IPluginContext,
        IPluginLogger,
        IPluginStorage,
        IUiDispatcher
    {
        public IPluginContext Plugin => this;

        public string CommandId => "edit";

        public CancellationToken CancellationToken => CancellationToken.None;

        public IUiDispatcher Dispatcher => this;

        public string PluginId => "json-editor";

        public string PluginDirectory => AppContext.BaseDirectory;

        public string DataDirectory => Path.GetTempPath();

        public IPluginStorage Storage => this;

        public IPluginLogger Log => this;

        public Version HostVersion => new(1, 0, 0);

        public void Close(CommandAction action)
        {
        }

        public void SetSearchInput(LauncherInput? input)
        {
        }

        public bool CheckAccess() => Avalonia.Threading.Dispatcher.UIThread.CheckAccess();

        public void Post(Action action) => Avalonia.Threading.Dispatcher.UIThread.Post(action);

        public Task InvokeAsync(Action action) =>
            Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(action).GetTask();

        public string? Get(string key) => null;

        public void Set(string key, string? value)
        {
        }

        public bool Remove(string key) => false;

        public IReadOnlyDictionary<string, string> GetAll() =>
            new Dictionary<string, string>(StringComparer.Ordinal);

        public void Debug(string message)
        {
        }

        public void Info(string message)
        {
        }

        public void Warn(string message)
        {
        }

        public void Error(string message, Exception? exception = null)
        {
        }
    }
}
