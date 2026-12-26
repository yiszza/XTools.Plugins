using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using XTools.Contracts;
using Todo.Services;
using Todo.Localization;

namespace Todo.Views;

internal enum TodoTab
{
    Unfinished,
    Today,
    Completed,
}

internal enum BannerTone
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>面板中一行任务的视图引用，供测试定位控件与断言渲染结果。</summary>
internal sealed class TodoRowView
{
    public required Guid ItemId { get; init; }

    public required string Title { get; init; }

    public bool Completed { get; init; }

    public bool Overdue { get; init; }

    public bool Editing { get; init; }

    public bool ConfirmingDelete { get; init; }

    public required Border Container { get; init; }

    public TextBlock? TitleText { get; init; }

    public TextBlock? SubtitleText { get; init; }

    public CheckBox? CheckBox { get; init; }

    public Button? EditButton { get; init; }

    public Button? DeleteButton { get; init; }

    public Button? RestoreButton { get; init; }

    public Button? ConfirmDeleteButton { get; init; }

    public Button? CancelDeleteButton { get; init; }

    public TextBox? EditTitleBox { get; init; }

    public TextBox? EditDateBox { get; init; }

    public TextBox? EditTimeBox { get; init; }

    public Button? EditSaveButton { get; init; }

    public Button? EditCancelButton { get; init; }

    public Button? EditRemoveReminderButton { get; init; }

    public TextBlock? EditErrorText { get; init; }
}

/// <summary>
/// 待办列表面板：顶部新增行（标题、日期、时间、移除提醒、保存），
/// 下方「未完成 / 今天 / 已完成」标签与任务列表。宿主搜索框仅筛选标题，不改动草稿。
/// </summary>
internal sealed partial class TodoLayout : UserControl, ILayout
{
    private readonly ILayoutContext _context;
    private readonly IUiDispatcher _dispatcher;
    private readonly TodoStore _store;
    private readonly ReminderScheduler? _scheduler;
    private readonly TimeProvider _timeProvider;
    private readonly IPluginLogger _log;
    private readonly TodoPalette _p;
    private readonly CancellationTokenSource _layoutCts;
    private readonly DispatcherTimer _overdueTimer;
    private readonly List<TodoRowView> _rowViews = new();
    private readonly Dictionary<TodoTab, Button> _tabButtons = new();
    private readonly Dictionary<TodoTab, TextBlock> _tabLabels = new();
    private readonly HashSet<Guid> _busyItems = new();

    private readonly TextBlock _titleSummaryText;
    private readonly Border _healthBanner;
    private readonly TextBlock _healthText;
    private readonly Button _reloadButton;
    private readonly Border _recoveredBanner;
    private readonly Border _persistBanner;
    private readonly TextBlock _persistText;
    private readonly Border _statusBanner;
    private readonly TextBlock _statusText;
    private readonly TextBox _addTitleBox;
    private readonly TextBox _addDateBox;
    private readonly TextBox _addTimeBox;
    private readonly Button _addRemoveButton;
    private readonly Button _addSaveButton;
    private readonly TextBlock _addHintText;
    private readonly TextBlock _addErrorText;
    private readonly Button _addKeepPlainButton;
    private readonly StackPanel _listPanel;
    private readonly ScrollViewer _listScroll;

    private TodoTab _selectedTab = TodoTab.Unfinished;
    private string _filterText = string.Empty;
    private string? _draftError;
    private bool _draftCanKeepPlain;
    private bool _addPendingInvalid;
    private bool _addBusy;
    private bool _settingAddFields;
    private int? _draftRelativeMinutes;

    // 记录由启动参数预填的字段文本：Avalonia 的 TextBox.TextChanged 可能延迟投递，若当前文本仍与预填值一致则忽略，
    // 避免把刚预填的相对时间说明或过期错误当成用户输入而清掉。
    private string? _prefillTitle;
    private string? _prefillDate;
    private string? _prefillTime;
    private EditState? _editing;
    private Guid? _pendingDeleteId;
    private string? _statusMessage;
    private BannerTone _statusTone;
    private bool _reloadBusy;
    private bool _disposed;

    private TextBox? _editTitleBox;
    private TextBox? _editDateBox;
    private TextBox? _editTimeBox;
    private Button? _editSaveButton;
    private Button? _editRemoveButton;
    private TextBlock? _editErrorText;

    public TodoLayout(
        ILayoutContext context,
        TodoStore store,
        ReminderScheduler? scheduler,
        TimeProvider timeProvider,
        string launcherArgument)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _dispatcher = context.Dispatcher;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _scheduler = scheduler;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _log = context.Plugin.Log;
        _p = new TodoPalette();
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        InitializeComponent();

        _titleSummaryText = TitleSummaryText;
        _healthBanner = HealthBannerView;
        _healthText = HealthText;
        _reloadButton = ReloadButtonView;
        _recoveredBanner = RecoveredBannerView;
        _persistBanner = PersistBannerView;
        _persistText = PersistText;
        _statusBanner = StatusBannerView;
        _statusText = StatusText;
        _addTitleBox = AddTitleBoxInput;
        _addDateBox = AddDateBoxInput;
        _addTimeBox = AddTimeBoxInput;
        _addRemoveButton = AddRemoveButtonView;
        _addSaveButton = AddSaveButtonView;
        _addHintText = AddHintTextView;
        _addErrorText = AddErrorTextView;
        _addKeepPlainButton = AddKeepPlainButtonView;
        _listPanel = ListPanel;
        _listScroll = ListScroll;
        _addErrorRow = AddErrorRow;

        _tabButtons[TodoTab.Unfinished] = TabUnfinishedButton;
        _tabButtons[TodoTab.Today] = TabTodayButton;
        _tabButtons[TodoTab.Completed] = TabCompletedButton;
        _tabLabels[TodoTab.Unfinished] = TabUnfinishedLabel;
        _tabLabels[TodoTab.Today] = TabTodayLabel;
        _tabLabels[TodoTab.Completed] = TabCompletedLabel;

        _recoveredBanner.Background = _p.WarningSoft;
        _recoveredBanner.BorderBrush = _p.Warning;
        _persistBanner.Background = _p.WarningSoft;
        _persistBanner.BorderBrush = _p.Warning;

        _addTitleBox.Text = string.Empty;
        _addDateBox.Text = string.Empty;
        _addTimeBox.Text = string.Empty;

        _reloadButton.Click += OnReloadClick;
        _addTitleBox.TextChanged += OnAddTitleChanged;
        _addTitleBox.KeyDown += OnAddFieldKeyDown;
        _addDateBox.TextChanged += OnAddDateOrTimeChanged;
        _addDateBox.KeyDown += OnAddFieldKeyDown;
        _addTimeBox.TextChanged += OnAddDateOrTimeChanged;
        _addTimeBox.KeyDown += OnAddFieldKeyDown;
        _addRemoveButton.Click += OnAddRemoveReminderClick;
        _addSaveButton.Click += OnAddSaveClick;
        _addKeepPlainButton.Click += OnKeepPlainClick;
        TabUnfinishedButton.Click += (_, _) => SelectTab(TodoTab.Unfinished);
        TabTodayButton.Click += (_, _) => SelectTab(TodoTab.Today);
        TabCompletedButton.Click += (_, _) => SelectTab(TodoTab.Completed);

        ApplyLauncherArgument(launcherArgument);

        _store.Changed += OnStoreChanged;
        if (_scheduler is not null)
        {
            _scheduler.PersistenceWarningChanged += OnPersistenceWarningChanged;
        }

        _overdueTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _overdueTimer.Tick += OnOverdueTick;
        _overdueTimer.Start();

        RefreshAll();
    }
    private Grid _addErrorRow;

    public Control Root => this;

    public string? SearchBoxPlaceholder => Strings.filter_placeholder.CurrentValue;

    internal TodoTab SelectedTab => _selectedTab;

    internal string FilterText => _filterText;

    internal IReadOnlyList<TodoRowView> RowViews => _rowViews;

    internal TextBox AddTitleBox => _addTitleBox;

    internal TextBox AddDateBox => _addDateBox;

    internal TextBox AddTimeBox => _addTimeBox;

    internal Button AddRemoveButton => _addRemoveButton;

    internal Button AddSaveButton => _addSaveButton;

    internal Button AddKeepPlainButton => _addKeepPlainButton;

    internal TextBlock AddErrorText => _addErrorText;

    internal TextBlock AddHintText => _addHintText;

    internal Button ReloadButton => _reloadButton;

    internal Border HealthBanner => _healthBanner;

    internal Border PersistBanner => _persistBanner;

    internal Border StatusBanner => _statusBanner;

    internal Border RecoveredBanner => _recoveredBanner;

    internal string? StatusMessage => _statusMessage;

    internal bool IsAddBusy => _addBusy;

    internal EditState? Editing => _editing;

    internal Button TabButton(TodoTab tab) => _tabButtons[tab];

    internal string TabLabel(TodoTab tab) => _tabLabels[tab].Text ?? string.Empty;

    public void OnSearchTextChanged(string text)
    {
        if (_disposed)
        {
            return;
        }

        _filterText = text?.Trim() ?? string.Empty;
        RebuildList();
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _store.Changed -= OnStoreChanged;
        if (_scheduler is not null)
        {
            _scheduler.PersistenceWarningChanged -= OnPersistenceWarningChanged;
        }

        _overdueTimer.Stop();
        _overdueTimer.Tick -= OnOverdueTick;
        try
        {
            _layoutCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _layoutCts.Dispose();
        _editing = null;
        _rowViews.Clear();
        _listPanel.Children.Clear();
        Content = null;
        return ValueTask.CompletedTask;
    }

    private void SelectTab(TodoTab tab)
    {
        if (_disposed)
        {
            return;
        }

        if (_selectedTab != tab)
        {
            _selectedTab = tab;
            _pendingDeleteId = null;
            if (_editing is not null && tab == TodoTab.Completed)
            {
                _editing = null;
            }

            UpdateTabs();
            RebuildList();
        }
    }

    private void UpdateTabs()
    {
        var snapshot = _store.Current;
        var nowLocal = _timeProvider.GetLocalNow();
        var today = nowLocal.Date;
        var timeZone = _timeProvider.LocalTimeZone;
        var unfinished = 0;
        var todayCount = 0;
        var completed = 0;
        foreach (var item in snapshot.Items)
        {
            if (item.CompletedUtc is not null)
            {
                completed++;
                continue;
            }

            unfinished++;
            if (item.RemindAtUtc is { } remind && TimeZoneInfo.ConvertTime(remind, timeZone).Date == today)
            {
                todayCount++;
            }
        }

        SetTabText(TodoTab.Unfinished, string.Format(Strings.tab_unfinished.CurrentValue, unfinished));
        SetTabText(TodoTab.Today, string.Format(Strings.tab_today.CurrentValue, todayCount));
        SetTabText(TodoTab.Completed, string.Format(Strings.tab_completed.CurrentValue, completed));
    }

    private void SetTabText(TodoTab tab, string text)
    {
        var button = _tabButtons[tab];
        var label = _tabLabels[tab];
        label.Text = text;
        AutomationProperties.SetName(button, text);
        var selected = tab == _selectedTab;
        label.Foreground = selected ? _p.AccentText : _p.PrimaryText;
        label.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
        button.Background = selected ? _p.AccentSoft : Brushes.Transparent;
        button.BorderBrush = Brushes.Transparent;
    }

    private void RefreshAll()
    {
        if (_disposed)
        {
            return;
        }

        UpdateAddControlsEnabled();
        UpdateBanners();
        UpdateTabs();
        RebuildList();
    }

    private void UpdateAddControlsEnabled()
    {
        var canEdit = _store.Current.CanWrite && !_addBusy;
        _addTitleBox.IsEnabled = canEdit;
        _addDateBox.IsEnabled = canEdit;
        _addTimeBox.IsEnabled = canEdit;
        _addRemoveButton.IsEnabled = canEdit;
        _addSaveButton.IsEnabled = canEdit;
        _addKeepPlainButton.IsEnabled = !_addBusy;
    }

    private void UpdateBanners()
    {
        var snapshot = _store.Current;
        if (!snapshot.IsLoaded)
        {
            SetBannerColors(_healthBanner, _p.AccentSoft, _p.Accent);
            _healthText.Text = Strings.loading_data.CurrentValue;
            _reloadButton.IsVisible = false;
            _healthBanner.IsVisible = true;
        }
        else if (snapshot.Health == TodoStoreHealth.Corrupted)
        {
            SetBannerColors(_healthBanner, _p.ErrorSoft, _p.Error);
            _healthText.Text = snapshot.HealthDetail ?? Strings.health_corrupt_readonly.CurrentValue;
            _reloadButton.IsVisible = true;
            _reloadButton.IsEnabled = !_reloadBusy;
            _healthBanner.IsVisible = true;
        }
        else if (snapshot.Health == TodoStoreHealth.UnsupportedVersion)
        {
            SetBannerColors(_healthBanner, _p.WarningSoft, _p.Warning);
            _healthText.Text = snapshot.HealthDetail ?? Strings.health_unsupported_version.CurrentValue;
            _reloadButton.IsVisible = true;
            _reloadButton.IsEnabled = !_reloadBusy;
            _healthBanner.IsVisible = true;
        }
        else
        {
            _healthBanner.IsVisible = false;
        }

        _recoveredBanner.IsVisible = snapshot.IsLoaded &&
                                    snapshot.Health == TodoStoreHealth.Healthy &&
                                    snapshot.RecoveredFromBackup;

        var warning = _scheduler?.PersistenceWarning;
        if (!string.IsNullOrEmpty(warning))
        {
            _persistText.Text = warning;
            _persistBanner.IsVisible = true;
        }
        else
        {
            _persistBanner.IsVisible = false;
        }

        UpdateStatusBanner();
    }

    private void UpdateStatusBanner()
    {
        if (string.IsNullOrEmpty(_statusMessage))
        {
            _statusBanner.IsVisible = false;
            return;
        }

        _statusText.Text = _statusMessage;
        switch (_statusTone)
        {
            case BannerTone.Success:
                SetBannerColors(_statusBanner, _p.SuccessSoft, _p.Success);
                _statusText.Foreground = _p.PrimaryText;
                break;
            case BannerTone.Warning:
                SetBannerColors(_statusBanner, _p.WarningSoft, _p.Warning);
                _statusText.Foreground = _p.PrimaryText;
                break;
            case BannerTone.Error:
                SetBannerColors(_statusBanner, _p.ErrorSoft, _p.Error);
                _statusText.Foreground = _p.PrimaryText;
                break;
            default:
                SetBannerColors(_statusBanner, _p.AccentSoft, _p.Accent);
                _statusText.Foreground = _p.PrimaryText;
                break;
        }

        _statusBanner.IsVisible = true;
    }

    private void SetStatus(string message, BannerTone tone)
    {
        _statusMessage = message;
        _statusTone = tone;
        UpdateStatusBanner();
    }

    private static void SetBannerColors(Border banner, IBrush background, IBrush border)
    {
        banner.Background = background;
        banner.BorderBrush = border;
    }

    private async void OnReloadClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || _reloadBusy)
        {
            return;
        }

        _reloadBusy = true;
        _reloadButton.IsEnabled = false;
        try
        {
            await Task.Run(() => _store.Reload(_layoutCts.Token));
            if (_disposed)
            {
                return;
            }

            SetStatus(Strings.data_reloaded.CurrentValue, BannerTone.Info);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Warn($"重新加载待办数据失败：{ex.GetType().Name}");
            if (!_disposed)
            {
                SetStatus(Strings.reload_failed.CurrentValue, BannerTone.Error);
            }
        }
        finally
        {
            _reloadBusy = false;
            if (!_disposed)
            {
                RefreshAll();
            }
        }
    }

    // ---------- 新增行 ----------

    private void ApplyLauncherArgument(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            return;
        }

        var parsed = DraftParser.ParseDraft(argument, _timeProvider);
        _settingAddFields = true;
        try
        {
            switch (parsed.Kind)
            {
                case DraftKind.Ok:
                    _addTitleBox.Text = parsed.Title;
                    if (parsed.RelativeMinutes is { } minutes)
                    {
                        _draftRelativeMinutes = minutes;
                        var preview = parsed.LocalRemindDateTime ?? DateTime.SpecifyKind(_timeProvider.GetLocalNow().DateTime, DateTimeKind.Unspecified).AddMinutes(minutes);
                        _addDateBox.Text = preview.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        _addTimeBox.Text = preview.ToString("HH:mm", CultureInfo.InvariantCulture);
                        _addHintText.Text = string.Format(Strings.relative_preview.CurrentValue, minutes, preview.ToString("HH:mm", CultureInfo.InvariantCulture));
                        _addHintText.IsVisible = true;
                    }
                    else if (parsed.LocalRemindDateTime is { } local)
                    {
                        _addDateBox.Text = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        _addTimeBox.Text = local.ToString("HH:mm", CultureInfo.InvariantCulture);
                    }

                    break;
                case DraftKind.Expired:
                    _addTitleBox.Text = parsed.Title;
                    if (parsed.LocalRemindDateTime is { } expiredLocal)
                    {
                        _addDateBox.Text = expiredLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        _addTimeBox.Text = expiredLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
                    }

                    _draftError = parsed.Message;
                    _draftCanKeepPlain = false;
                    _addPendingInvalid = false;
                    break;
                case DraftKind.Invalid:
                    // 疑似时间但无效时保留完整草稿，提示修正，并可选择按普通文本保留。
                    _addTitleBox.Text = argument.Trim();
                    _draftError = parsed.Message;
                    _draftCanKeepPlain = parsed.CanKeepPlain;
                    _addPendingInvalid = true;
                    break;
            }
        }
        finally
        {
            _settingAddFields = false;
        }

        _prefillTitle = _addTitleBox.Text ?? string.Empty;
        _prefillDate = _addDateBox.Text ?? string.Empty;
        _prefillTime = _addTimeBox.Text ?? string.Empty;
        UpdateAddHintAndError();
    }

    private void OnAddTitleChanged(object? sender, TextChangedEventArgs e)
    {
        if (_settingAddFields || _disposed)
        {
            return;
        }

        if (_prefillTitle is not null)
        {
            if (string.Equals(_addTitleBox.Text ?? string.Empty, _prefillTitle, StringComparison.Ordinal))
            {
                // 预填产生的延迟通知，不代表用户修改。
                return;
            }

            _prefillTitle = null;
        }

        if (_addPendingInvalid && !_draftCanKeepPlain)
        {
            // 空标题或超长标题这类问题在用户修改标题后重新按当前字段校验。
            _addPendingInvalid = false;
            _draftError = null;
            UpdateAddErrorUi();
        }
        else if (!_addPendingInvalid && _draftError is not null)
        {
            _draftError = null;
            UpdateAddErrorUi();
        }
    }

    private void OnAddDateOrTimeChanged(object? sender, TextChangedEventArgs e)
    {
        if (_settingAddFields || _disposed)
        {
            return;
        }

        if (_prefillDate is not null
            && string.Equals(_addDateBox.Text ?? string.Empty, _prefillDate, StringComparison.Ordinal)
            && string.Equals(_addTimeBox.Text ?? string.Empty, _prefillTime ?? string.Empty, StringComparison.Ordinal))
        {
            // 预填产生的延迟通知，不代表用户修改。
            return;
        }

        _prefillDate = null;
        _prefillTime = null;
        _draftRelativeMinutes = null;
        _addHintText.IsVisible = false;
        if (!string.IsNullOrWhiteSpace(_addDateBox.Text) || !string.IsNullOrWhiteSpace(_addTimeBox.Text))
        {
            _addPendingInvalid = false;
            _draftCanKeepPlain = false;
        }

        if (!_addPendingInvalid && _draftError is not null)
        {
            _draftError = null;
        }

        UpdateAddErrorUi();
    }

    private void OnAddFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = SubmitAddAsync();
        }
    }

    private void OnAddRemoveReminderClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || _addBusy)
        {
            return;
        }

        _settingAddFields = true;
        try
        {
            _addDateBox.Text = string.Empty;
            _addTimeBox.Text = string.Empty;
        }
        finally
        {
            _settingAddFields = false;
        }

        _draftRelativeMinutes = null;
        _addHintText.IsVisible = false;
        _prefillTitle = null;
        _prefillDate = null;
        _prefillTime = null;
        _addPendingInvalid = false;
        _draftCanKeepPlain = false;
        _draftError = null;
        UpdateAddErrorUi();
    }

    private void OnKeepPlainClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed || _addBusy)
        {
            return;
        }

        // 保留当前标题文本（完整草稿），清除提醒与错误，之后可按普通文本保存。
        _addPendingInvalid = false;
        _draftCanKeepPlain = false;
        _draftError = null;
        _draftRelativeMinutes = null;
        _prefillDate = null;
        _prefillTime = null;
        _settingAddFields = true;
        try
        {
            _addDateBox.Text = string.Empty;
            _addTimeBox.Text = string.Empty;
        }
        finally
        {
            _settingAddFields = false;
        }

        _addHintText.IsVisible = false;
        UpdateAddErrorUi();
        TryFocus(_addTitleBox);
    }

    private void OnAddSaveClick(object? sender, RoutedEventArgs e)
    {
        _ = SubmitAddAsync();
    }

    private async Task SubmitAddAsync()
    {
        if (_disposed || _addBusy)
        {
            return;
        }

        // 新的提交尝试先清掉上一次的成功提示，失败时不能保留“已添加任务。”造成误导。
        ClearStatus();

        if (_addPendingInvalid)
        {
            UpdateAddErrorUi();
            return;
        }

        var snapshot = _store.Current;
        if (!snapshot.IsLoaded)
        {
            SetAddError(Strings.data_not_loaded_wait.CurrentValue, canKeepPlain: false);
            return;
        }

        if (!snapshot.CanWrite)
        {
            SetAddError(snapshot.HealthDetail ?? Strings.data_not_writable_resolve.CurrentValue, canKeepPlain: false);
            return;
        }

        var title = (_addTitleBox.Text ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            SetAddError(Strings.title_required.CurrentValue, canKeepPlain: false);
            return;
        }

        if (title.Length > TodoStore.MaxTitleLength)
        {
            SetAddError(string.Format(Strings.title_too_long.CurrentValue, TodoStore.MaxTitleLength), canKeepPlain: false);
            return;
        }

        DateTimeOffset? remindUtc;
        if (_draftRelativeMinutes is { } minutes)
        {
            if (minutes < DraftParser.MinRelativeMinutes || minutes > DraftParser.MaxRelativeMinutes)
            {
                SetAddError(Strings.relative_minutes_invalid.CurrentValue, canKeepPlain: false);
                return;
            }

            remindUtc = _timeProvider.GetUtcNow().ToUniversalTime().AddMinutes(minutes);
        }
        else
        {
            var fields = DraftParser.ResolveDateFields(_addDateBox.Text, _addTimeBox.Text, _timeProvider);
            if (fields.Kind != ReminderFieldKind.Ok && fields.Kind != ReminderFieldKind.None)
            {
                SetAddError(fields.Message ?? Strings.invalid_reminder_time_fix.CurrentValue, canKeepPlain: false);
                return;
            }

            remindUtc = fields.RemindAtUtc;
        }

        _addBusy = true;
        _draftError = null;
        _draftCanKeepPlain = false;
        UpdateAddErrorUi();
        UpdateAddControlsEnabled();
        try
        {
            await Task.Run(() => _store.Add(title, remindUtc, _layoutCts.Token));
            if (_disposed)
            {
                return;
            }

            ClearAddDraft();
            SetStatus(Strings.task_added.CurrentValue, BannerTone.Success);
            RefreshAll();
            TryFocus(_addTitleBox);
        }
        catch (OperationCanceledException)
        {
        }
        catch (TodoStoreException ex)
        {
            if (!_disposed)
            {
                SetAddError(ex.Message, canKeepPlain: false);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"新增任务失败：{ex.GetType().Name}");
            if (!_disposed)
            {
                SetAddError(Strings.save_failed_retry.CurrentValue, canKeepPlain: false);
            }
        }
        finally
        {
            if (!_disposed)
            {
                _addBusy = false;
                UpdateAddControlsEnabled();
            }
        }
    }

    private void ClearAddDraft()
    {
        _settingAddFields = true;
        try
        {
            _addTitleBox.Text = string.Empty;
            _addDateBox.Text = string.Empty;
            _addTimeBox.Text = string.Empty;
        }
        finally
        {
            _settingAddFields = false;
        }

        _draftRelativeMinutes = null;
        _addPendingInvalid = false;
        _draftCanKeepPlain = false;
        _draftError = null;
        _prefillTitle = null;
        _prefillDate = null;
        _prefillTime = null;
        _addHintText.IsVisible = false;
        UpdateAddErrorUi();
    }

    private void ClearStatus()
    {
        if (_statusMessage is null)
        {
            return;
        }

        _statusMessage = null;
        UpdateStatusBanner();
    }

    private void SetAddError(string message, bool canKeepPlain)
    {
        _draftError = message;
        _draftCanKeepPlain = canKeepPlain;
        UpdateAddErrorUi();
    }

    private void UpdateAddHintAndError()
    {
        _addHintText.IsVisible = _draftRelativeMinutes is not null;
        UpdateAddErrorUi();
    }

    private void UpdateAddErrorUi()
    {
        var hasError = !string.IsNullOrEmpty(_draftError);
        _addErrorText.Text = hasError ? _draftError : string.Empty;
        _addErrorText.IsVisible = hasError;
        _addKeepPlainButton.IsVisible = hasError && _draftCanKeepPlain;
        _addErrorRow.IsVisible = hasError;
    }

    // ---------- 列表 ----------

    private void OnStoreChanged(TodoSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            HandleStoreChangedOnUi();
            return;
        }

        try
        {
            _dispatcher.Post(() =>
            {
                if (!_disposed)
                {
                    HandleStoreChangedOnUi();
                }
            });
        }
        catch (Exception ex)
        {
            _log.Warn($"投递待办面板刷新失败：{ex.GetType().Name}");
        }
    }

    private void HandleStoreChangedOnUi()
    {
        if (_disposed)
        {
            return;
        }

        var latest = _store.Current;
        if (_editing is { } editing)
        {
            var current = latest.Find(editing.ItemId);
            if (current is null || current.CompletedUtc is not null)
            {
                _editing = null;
                SetStatus(Strings.edit_cancelled.CurrentValue, BannerTone.Warning);
            }
            else if (current.Revision != editing.ExpectedRevision)
            {
                if (string.Equals(current.Title, editing.OriginalTitle, StringComparison.Ordinal) &&
                    SameInstant(current.RemindAtUtc, editing.OriginalRemindAtUtc))
                {
                    // 只有通知标记等非编辑字段变化：静默更新修订号，保留用户输入。
                    editing.ExpectedRevision = current.Revision;
                }
                else
                {
                    _editing = null;
                    SetStatus(Strings.edit_conflict_retry.CurrentValue, BannerTone.Warning);
                }
            }
        }

        if (_pendingDeleteId is { } pending && latest.Find(pending) is null)
        {
            _pendingDeleteId = null;
        }

        RefreshAll();
    }

    private void OnPersistenceWarningChanged()
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            UpdateBanners();
            return;
        }

        try
        {
            _dispatcher.Post(() =>
            {
                if (!_disposed)
                {
                    UpdateBanners();
                }
            });
        }
        catch (Exception ex)
        {
            _log.Warn($"投递提醒状态提示失败：{ex.GetType().Name}");
        }
    }

    private void OnOverdueTick(object? sender, EventArgs e)
    {
        if (_disposed || _editing is not null)
        {
            return;
        }

        UpdateTabs();
        RebuildList();
    }

    private void RebuildList()
    {
        if (_disposed)
        {
            return;
        }

        _rowViews.Clear();
        _listPanel.Children.Clear();
        _editTitleBox = null;
        _editDateBox = null;
        _editTimeBox = null;
        _editSaveButton = null;
        _editRemoveButton = null;
        _editErrorText = null;

        var snapshot = _store.Current;
        if (!snapshot.IsLoaded)
        {
            _listPanel.Children.Add(BuildInfoCard(Strings.loading_data.CurrentValue));
            return;
        }

        if (snapshot.Health != TodoStoreHealth.Healthy)
        {
            _listPanel.Children.Add(BuildInfoCard(Strings.list_not_writable_reload.CurrentValue));
            return;
        }

        var nowUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var today = _timeProvider.GetLocalNow().Date;
        var timeZone = _timeProvider.LocalTimeZone;
        var items = FilterAndSort(snapshot.Items, _selectedTab, _filterText, nowUtc, timeZone, today);

        // 正在编辑的任务即使被筛选隐藏也保留在列表顶部，避免输入丢失。
        if (_editing is { } editing && items.TrueForAll(i => i.Id != editing.ItemId))
        {
            var editingItem = snapshot.Find(editing.ItemId);
            if (editingItem is not null && editingItem.CompletedUtc is null)
            {
                items.Insert(0, editingItem);
            }
        }

        if (items.Count == 0)
        {
            _listPanel.Children.Add(BuildEmptyState(snapshot, today, timeZone));
            return;
        }

        foreach (var item in items)
        {
            var row = BuildRow(item, nowUtc, timeZone);
            _rowViews.Add(row.View);
            _listPanel.Children.Add(row.Control);
        }
    }

    private static List<TodoItem> FilterAndSort(
        IReadOnlyList<TodoItem> items,
        TodoTab tab,
        string filter,
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone,
        DateTime today)
    {
        var result = new List<TodoItem>();
        foreach (var item in items)
        {
            switch (tab)
            {
                case TodoTab.Unfinished when item.CompletedUtc is not null:
                case TodoTab.Completed when item.CompletedUtc is null:
                    continue;
                case TodoTab.Today:
                    if (item.CompletedUtc is not null || item.RemindAtUtc is not { } remind ||
                        TimeZoneInfo.ConvertTime(remind, timeZone).Date != today)
                    {
                        continue;
                    }

                    break;
            }

            if (filter.Length > 0 && !item.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(item);
        }

        if (tab == TodoTab.Completed)
        {
            result.Sort(static (left, right) =>
            {
                var compare = Nullable.Compare(right.CompletedUtc, left.CompletedUtc);
                if (compare != 0)
                {
                    return compare;
                }

                compare = right.UpdatedUtc.CompareTo(left.UpdatedUtc);
                return compare != 0 ? compare : left.Id.CompareTo(right.Id);
            });
        }
        else
        {
            result.Sort((left, right) =>
            {
                var compare = ReminderGroup(left, nowUtc).CompareTo(ReminderGroup(right, nowUtc));
                if (compare != 0)
                {
                    return compare;
                }

                var leftGroup = ReminderGroup(left, nowUtc);
                if (leftGroup == 2)
                {
                    compare = right.CreatedUtc.CompareTo(left.CreatedUtc);
                    return compare != 0 ? compare : left.Id.CompareTo(right.Id);
                }

                compare = Nullable.Compare(left.RemindAtUtc, right.RemindAtUtc);
                if (compare != 0)
                {
                    return compare;
                }

                compare = right.CreatedUtc.CompareTo(left.CreatedUtc);
                return compare != 0 ? compare : left.Id.CompareTo(right.Id);
            });
        }

        return result;
    }

    /// <summary>0=逾期，1=未来，2=无提醒。</summary>
    private static int ReminderGroup(TodoItem item, DateTimeOffset nowUtc)
    {
        if (item.RemindAtUtc is not { } remind)
        {
            return 2;
        }

        return remind <= nowUtc ? 0 : 1;
    }

    private Control BuildEmptyState(TodoSnapshot snapshot, DateTime today, TimeZoneInfo timeZone)
    {
        if (snapshot.Items.Count == 0)
        {
            var empty = new TodoEmptyStateControl();
            empty.ShowNoTodos();
            return empty;
        }

        if (_filterText.Length > 0)
        {
            return BuildInfoCard(Strings.empty_no_match.CurrentValue);
        }

        var message = _selectedTab switch
        {
            TodoTab.Today => Strings.empty_today.CurrentValue,
            TodoTab.Completed => Strings.empty_completed.CurrentValue,
            _ => Strings.empty_unfinished.CurrentValue,
        };
        return BuildInfoCard(message);
    }

    private Control BuildInfoCard(string message)
    {
        var empty = new TodoEmptyStateControl();
        empty.SetMessage(message);
        return empty;
    }

    private (Control Control, TodoRowView View) BuildRow(TodoItem item, DateTimeOffset nowUtc, TimeZoneInfo timeZone)
    {
        if (_editing is { } edit && edit.ItemId == item.Id)
        {
            return BuildEditRow(item, edit);
        }

        var completed = item.CompletedUtc is not null;
        var busy = _busyItems.Contains(item.Id);
        var canWrite = _store.Current.CanWrite;
        var overdue = !completed && item.RemindAtUtc is { } r && r <= nowUtc;
        var confirming = _pendingDeleteId == item.Id;

        var row = new TodoRowControl();
        var container = row.RowBorderControl;
        container.Background = completed ? _p.Well : _p.Card;
        row.IsOverdue = overdue;
        container.BorderBrush = _p.CardBorder;
        container.BorderThickness = new Thickness(1);
        container.CornerRadius = new CornerRadius(8);

        var titleText = row.TitleTextControl;
        titleText.Text = item.Title;
        titleText.Foreground = completed ? _p.SecondaryText : _p.PrimaryText;
        titleText.TextDecorations = completed ? TextDecorations.Strikethrough : null;

        var subtitle = BuildSubtitle(item, nowUtc, completed, timeZone);
        var subtitleText = row.SubtitleTextControl;
        subtitleText.Text = subtitle.Text;
        subtitleText.Foreground = subtitle.Brush;
        subtitleText.FontWeight = subtitle.Bold ? FontWeight.SemiBold : FontWeight.Normal;

        var checkBox = row.CompletionCheckControl;
        checkBox.IsChecked = completed;
        checkBox.IsEnabled = canWrite && !busy;
        AutomationProperties.SetName(
            checkBox,
            string.Format(completed ? Strings.restore_task_aria.CurrentValue : Strings.complete_task_aria.CurrentValue, item.Title));
        checkBox.Click += completed
            ? (_, _) => _ = RestoreItemAsync(item)
            : (_, _) => _ = CompleteItemAsync(item);

        row.EditButtonControl.IsVisible = false;
        row.DeleteButtonControl.IsVisible = false;
        row.RestoreButtonControl.IsVisible = false;
        row.ConfirmDeleteButtonControl.IsVisible = false;
        row.CancelDeleteButtonControl.IsVisible = false;

        Button? editButton = null;
        Button? deleteButton = null;
        Button? restoreButton = null;
        Button? confirmButton = null;
        Button? cancelButton = null;

        if (confirming)
        {
            confirmButton = row.ConfirmDeleteButtonControl;
            confirmButton.IsVisible = true;
            confirmButton.IsEnabled = canWrite && !busy;
            confirmButton.Background = _p.ErrorSoft;
            confirmButton.BorderBrush = _p.Error;
            confirmButton.BorderThickness = new Thickness(1);
            row.ConfirmDeleteButtonTextControl.Text = Strings.confirm_delete.CurrentValue;
            row.ConfirmDeleteButtonTextControl.Foreground = _p.Error;
            AutomationProperties.SetName(confirmButton, string.Format(Strings.confirm_delete_aria.CurrentValue, item.Title));
            confirmButton.Click += (_, _) => _ = DeleteItemAsync(item);

            cancelButton = row.CancelDeleteButtonControl;
            cancelButton.IsVisible = true;
            cancelButton.IsEnabled = !busy;
            cancelButton.Background = _p.Well;
            cancelButton.BorderBrush = _p.WellBorder;
            cancelButton.BorderThickness = new Thickness(1);
            row.CancelDeleteButtonTextControl.Text = Strings.cancel.CurrentValue;
            row.CancelDeleteButtonTextControl.Foreground = _p.PrimaryText;
            AutomationProperties.SetName(cancelButton, string.Format(Strings.cancel_delete_aria.CurrentValue, item.Title));
            cancelButton.Click += (_, _) =>
            {
                if (_disposed)
                {
                    return;
                }

                if (_pendingDeleteId == item.Id)
                {
                    _pendingDeleteId = null;
                }

                RebuildList();
            };
        }
        else if (completed)
        {
            restoreButton = row.RestoreButtonControl;
            restoreButton.IsVisible = true;
            restoreButton.IsEnabled = canWrite && !busy;
            var label = Strings.restore.CurrentValue;
            AutomationProperties.SetName(restoreButton, string.Format(Strings.restore_task_aria.CurrentValue, item.Title));
            ToolTip.SetTip(restoreButton, label);
            restoreButton.Click += (_, _) => _ = RestoreItemAsync(item);

            deleteButton = ConfigureDeleteButton(row.DeleteButtonControl, item, canWrite && !busy);
        }
        else
        {
            editButton = row.EditButtonControl;
            editButton.IsVisible = true;
            editButton.IsEnabled = canWrite && !busy;
            var label = Strings.edit.CurrentValue;
            AutomationProperties.SetName(editButton, string.Format(Strings.edit_task_aria.CurrentValue, item.Title));
            ToolTip.SetTip(editButton, label);
            editButton.Click += (_, _) => BeginEdit(item);

            deleteButton = ConfigureDeleteButton(row.DeleteButtonControl, item, canWrite && !busy);
        }

        var view = new TodoRowView
        {
            ItemId = item.Id,
            Title = item.Title,
            Completed = completed,
            Overdue = overdue,
            ConfirmingDelete = confirming,
            Container = container,
            TitleText = titleText,
            SubtitleText = subtitleText,
            CheckBox = checkBox,
            EditButton = editButton,
            DeleteButton = deleteButton,
            RestoreButton = restoreButton,
            ConfirmDeleteButton = confirmButton,
            CancelDeleteButton = cancelButton,
        };
        return (row, view);
    }

    private Button ConfigureDeleteButton(Button button, TodoItem item, bool enabled)
    {
        button.IsVisible = true;
        button.IsEnabled = enabled;
        var label = Strings.delete.CurrentValue;
        AutomationProperties.SetName(button, string.Format(Strings.delete_task_aria.CurrentValue, item.Title));
        ToolTip.SetTip(button, label);
        button.Click += (_, _) =>
        {
            if (_disposed || !_store.Current.CanWrite || _busyItems.Contains(item.Id))
            {
                return;
            }

            _pendingDeleteId = item.Id;
            RebuildList();
        };
        return button;
    }
    private (string Text, IBrush Brush, bool Bold) BuildSubtitle(
        TodoItem item,
        DateTimeOffset nowUtc,
        bool completed,
        TimeZoneInfo timeZone)
    {
        if (completed && item.CompletedUtc is { } completedUtc)
        {
            return (string.Format(Strings.completed_at.CurrentValue, FormatLocal(completedUtc, timeZone)), _p.TertiaryText, false);
        }

        if (item.RemindAtUtc is not { } remind)
        {
            return (Strings.no_reminder.CurrentValue, _p.TertiaryText, false);
        }

        var formatted = FormatLocal(remind, timeZone);
        if (remind <= nowUtc)
        {
            return (string.Format(Strings.overdue.CurrentValue, formatted), _p.Error, true);
        }

        return (string.Format(Strings.reminder.CurrentValue, formatted), _p.AccentText, false);
    }

    private static string FormatLocal(DateTimeOffset utc, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTime(utc, timeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private (Control Control, TodoRowView View) BuildEditRow(TodoItem item, EditState edit)
    {
        var canEdit = _store.Current.CanWrite && !edit.Busy;
        var row = new TodoRowControl();
        var container = row.RowBorderControl;
        container.BoxShadow = FluentSurface.Lift;
        container.Background = _p.Card;
        container.BorderBrush = _p.Accent;
        container.BorderThickness = new Thickness(1);
        container.CornerRadius = new CornerRadius(8);
        container.Padding = new Thickness(10, 8);
        row.DisplayPanelControl.IsVisible = false;
        row.EditPanelControl.IsVisible = true;

        var titleBox = row.EditTitleBoxControl;
        titleBox.Text = edit.Title;
        titleBox.PlaceholderText = Strings.edit_task_title.CurrentValue;
        titleBox.IsEnabled = canEdit;
        AutomationProperties.SetName(titleBox, Strings.edit_task_title_aria.CurrentValue);
        titleBox.TextChanged += (_, _) =>
        {
            if (_disposed || _editing != edit)
            {
                return;
            }

            edit.Title = titleBox.Text ?? string.Empty;
            ClearEditError(edit);
        };
        titleBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = SubmitEditAsync();
            }
        };

        var dateBox = row.EditDateBoxControl;
        dateBox.Text = edit.DateText;
        dateBox.PlaceholderText = Strings.edit_date_placeholder.CurrentValue;
        dateBox.IsEnabled = canEdit;
        AutomationProperties.SetName(dateBox, Strings.edit_date_aria.CurrentValue);
        dateBox.TextChanged += (_, _) =>
        {
            if (_disposed || _editing != edit)
            {
                return;
            }

            edit.DateText = dateBox.Text ?? string.Empty;
            ClearEditError(edit);
        };

        var timeBox = row.EditTimeBoxControl;
        timeBox.Text = edit.TimeText;
        timeBox.PlaceholderText = Strings.edit_time_placeholder.CurrentValue;
        timeBox.IsEnabled = canEdit;
        AutomationProperties.SetName(timeBox, Strings.edit_time_aria.CurrentValue);
        timeBox.TextChanged += (_, _) =>
        {
            if (_disposed || _editing != edit)
            {
                return;
            }

            edit.TimeText = timeBox.Text ?? string.Empty;
            ClearEditError(edit);
        };

        var removeButton = row.EditRemoveReminderButtonControl;
        removeButton.IsEnabled = canEdit;
        row.EditRemoveReminderButtonTextControl.Text = Strings.remove_reminder.CurrentValue;
        AutomationProperties.SetName(removeButton, Strings.edit_remove_reminder_aria.CurrentValue);
        removeButton.Click += (_, _) =>
        {
            if (_disposed || _editing != edit || edit.Busy)
            {
                return;
            }

            dateBox.Text = string.Empty;
            timeBox.Text = string.Empty;
            edit.DateText = string.Empty;
            edit.TimeText = string.Empty;
            ClearEditError(edit);
            TryFocus(titleBox);
        };

        var saveButton = row.EditSaveButtonControl;
        saveButton.Classes.Add("accent");
        saveButton.IsEnabled = canEdit;
        row.EditSaveButtonTextControl.Text = Strings.save.CurrentValue;
        AutomationProperties.SetName(saveButton, Strings.save_changes_aria.CurrentValue);
        saveButton.Click += (_, _) => _ = SubmitEditAsync();

        var cancelButton = row.EditCancelButtonControl;
        cancelButton.IsEnabled = !edit.Busy;
        row.EditCancelButtonTextControl.Text = Strings.cancel.CurrentValue;
        AutomationProperties.SetName(cancelButton, Strings.cancel_editing_aria.CurrentValue);
        cancelButton.Click += (_, _) =>
        {
            if (_disposed || _editing != edit || edit.Busy)
            {
                return;
            }

            _editing = null;
            RebuildList();
        };

        var errorText = row.EditErrorTextControl;
        errorText.Text = edit.Error ?? string.Empty;
        errorText.IsVisible = !string.IsNullOrEmpty(edit.Error);

        _editTitleBox = titleBox;
        _editDateBox = dateBox;
        _editTimeBox = timeBox;
        _editSaveButton = saveButton;
        _editRemoveButton = removeButton;
        _editErrorText = errorText;

        var view = new TodoRowView
        {
            ItemId = item.Id,
            Title = item.Title,
            Editing = true,
            Container = container,
            EditTitleBox = titleBox,
            EditDateBox = dateBox,
            EditTimeBox = timeBox,
            EditSaveButton = saveButton,
            EditCancelButton = cancelButton,
            EditRemoveReminderButton = removeButton,
            EditErrorText = errorText,
        };
        return (row, view);
    }
    private void ClearEditError(EditState edit)
    {
        if (edit.Error is null)
        {
            return;
        }

        edit.Error = null;
        if (_editErrorText is not null)
        {
            _editErrorText.Text = string.Empty;
            _editErrorText.IsVisible = false;
        }
    }

    private void BeginEdit(TodoItem item)
    {
        if (_disposed || item.CompletedUtc is not null || !_store.Current.CanWrite || _busyItems.Contains(item.Id))
        {
            return;
        }

        _pendingDeleteId = null;
        var timeZone = _timeProvider.LocalTimeZone;
        var local = item.RemindAtUtc is { } remind ? TimeZoneInfo.ConvertTime(remind, timeZone) : (DateTimeOffset?)null;
        var dateText = local?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        var timeText = local?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;
        _editing = new EditState
        {
            ItemId = item.Id,
            ExpectedRevision = item.Revision,
            OriginalTitle = item.Title,
            OriginalRemindAtUtc = item.RemindAtUtc,
            Title = item.Title,
            DateText = dateText,
            TimeText = timeText,
            InitialDateText = dateText,
            InitialTimeText = timeText,
        };
        RebuildList();
        var box = _editTitleBox;
        if (box is not null)
        {
            _dispatcher.Post(() =>
            {
                if (!_disposed && _editing?.ItemId == item.Id)
                {
                    TryFocus(box);
                    box.SelectAll();
                }
            });
        }
    }

    private async Task SubmitEditAsync()
    {
        if (_disposed || _editing is not { } edit || edit.Busy)
        {
            return;
        }

        // 以输入框当前文本为准，避免 TextChanged 延迟投递时保存到旧值。
        if (_editTitleBox is not null)
        {
            edit.Title = _editTitleBox.Text ?? string.Empty;
        }

        if (_editDateBox is not null)
        {
            edit.DateText = _editDateBox.Text ?? string.Empty;
        }

        if (_editTimeBox is not null)
        {
            edit.TimeText = _editTimeBox.Text ?? string.Empty;
        }

        if (!_store.Current.CanWrite)
        {
            edit.Error = _store.Current.HealthDetail ?? Strings.edit_data_not_writable.CurrentValue;
            ShowEditError(edit);
            return;
        }

        var title = (edit.Title ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            edit.Error = Strings.title_required.CurrentValue;
            ShowEditError(edit);
            return;
        }

        if (title.Length > TodoStore.MaxTitleLength)
        {
            edit.Error = string.Format(Strings.title_too_long.CurrentValue, TodoStore.MaxTitleLength);
            ShowEditError(edit);
            return;
        }

        var resolved = DraftParser.ResolveDateFields(
            edit.DateText,
            edit.TimeText,
            _timeProvider,
            edit.InitialDateText,
            edit.InitialTimeText,
            edit.OriginalRemindAtUtc);
        if (resolved.Kind != ReminderFieldKind.Ok && resolved.Kind != ReminderFieldKind.None)
        {
            edit.Error = resolved.Message ?? Strings.invalid_reminder_time_fix.CurrentValue;
            ShowEditError(edit);
            return;
        }

        var newRemind = resolved.Kind == ReminderFieldKind.None ? null : resolved.RemindAtUtc;
        edit.Busy = true;
        edit.Error = null;
        ShowEditError(edit);
        UpdateEditControlsEnabled(edit, enabled: false);
        try
        {
            await Task.Run(() => _store.Update(edit.ItemId, edit.ExpectedRevision, title, newRemind, _layoutCts.Token));
            if (_disposed)
            {
                return;
            }

            if (ReferenceEquals(_editing, edit))
            {
                _editing = null;
            }

            SetStatus(Strings.changes_saved.CurrentValue, BannerTone.Success);
            RefreshAll();
        }
        catch (OperationCanceledException)
        {
        }
        catch (TodoStoreException ex)
        {
            if (_disposed)
            {
                return;
            }

            if (ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound)
            {
                if (ReferenceEquals(_editing, edit))
                {
                    _editing = null;
                }

                SetStatus(Strings.edit_modified_retry.CurrentValue, BannerTone.Warning);
                RefreshAll();
            }
            else
            {
                edit.Busy = false;
                edit.Error = ex.Message;
                ShowEditError(edit);
                UpdateEditControlsEnabled(edit, enabled: true);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"保存任务修改失败：{ex.GetType().Name}");
            if (_disposed)
            {
                return;
            }

            edit.Busy = false;
            edit.Error = Strings.save_failed_retry.CurrentValue;
            ShowEditError(edit);
            UpdateEditControlsEnabled(edit, enabled: true);
        }
        finally
        {
            if (!_disposed && ReferenceEquals(_editing, edit) && edit.Busy && edit.Error is null)
            {
                edit.Busy = false;
            }
        }
    }

    private void ShowEditError(EditState edit)
    {
        if (!ReferenceEquals(_editing, edit))
        {
            return;
        }

        if (_editErrorText is not null)
        {
            _editErrorText.Text = edit.Error ?? string.Empty;
            _editErrorText.IsVisible = !string.IsNullOrEmpty(edit.Error);
        }
    }

    private void UpdateEditControlsEnabled(EditState edit, bool enabled)
    {
        if (!ReferenceEquals(_editing, edit))
        {
            return;
        }

        if (_editTitleBox is not null)
        {
            _editTitleBox.IsEnabled = enabled;
        }

        if (_editDateBox is not null)
        {
            _editDateBox.IsEnabled = enabled;
        }

        if (_editTimeBox is not null)
        {
            _editTimeBox.IsEnabled = enabled;
        }

        if (_editRemoveButton is not null)
        {
            _editRemoveButton.IsEnabled = enabled;
        }

        if (_editSaveButton is not null)
        {
            _editSaveButton.IsEnabled = enabled;
        }
    }

    private async Task CompleteItemAsync(TodoItem item)
    {
        if (_disposed || _busyItems.Contains(item.Id))
        {
            return;
        }

        if (!_store.Current.CanWrite)
        {
            SetStatus(_store.Current.HealthDetail ?? Strings.edit_data_not_writable.CurrentValue, BannerTone.Error);
            RefreshAll();
            return;
        }

        _busyItems.Add(item.Id);
        RebuildList();
        try
        {
            await Task.Run(() => _store.Complete(item.Id, item.Revision, _layoutCts.Token));
            if (_disposed)
            {
                return;
            }

            SetStatus(Strings.task_completed.CurrentValue, BannerTone.Success);
            RefreshAll();
        }
        catch (OperationCanceledException)
        {
        }
        catch (TodoStoreException ex)
        {
            if (!_disposed)
            {
                SetStatus(
                    ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound
                        ? Strings.task_modified_refreshed.CurrentValue
                        : ex.Message,
                    ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound ? BannerTone.Warning : BannerTone.Error);
                RefreshAll();
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"完成任务失败：{ex.GetType().Name}");
            if (!_disposed)
            {
                SetStatus(Strings.save_failed_retry.CurrentValue, BannerTone.Error);
                RefreshAll();
            }
        }
        finally
        {
            _busyItems.Remove(item.Id);
            if (!_disposed)
            {
                RefreshAll();
            }
        }
    }

    private async Task RestoreItemAsync(TodoItem item)
    {
        if (_disposed || _busyItems.Contains(item.Id))
        {
            return;
        }

        if (!_store.Current.CanWrite)
        {
            SetStatus(_store.Current.HealthDetail ?? Strings.edit_data_not_writable.CurrentValue, BannerTone.Error);
            RefreshAll();
            return;
        }

        _busyItems.Add(item.Id);
        RebuildList();
        try
        {
            var result = await Task.Run(() => _store.Restore(item.Id, item.Revision, _layoutCts.Token));
            if (_disposed)
            {
                return;
            }

            if (result.ReminderCleared)
            {
                SetStatus(Strings.task_restored_reminder_cleared.CurrentValue, BannerTone.Warning);
            }
            else
            {
                SetStatus(Strings.task_restored.CurrentValue, BannerTone.Success);
            }

            RefreshAll();
        }
        catch (OperationCanceledException)
        {
        }
        catch (TodoStoreException ex)
        {
            if (!_disposed)
            {
                SetStatus(
                    ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound
                        ? Strings.task_modified_refreshed.CurrentValue
                        : ex.Message,
                    ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound ? BannerTone.Warning : BannerTone.Error);
                RefreshAll();
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"恢复任务失败：{ex.GetType().Name}");
            if (!_disposed)
            {
                SetStatus(Strings.save_failed_retry.CurrentValue, BannerTone.Error);
                RefreshAll();
            }
        }
        finally
        {
            _busyItems.Remove(item.Id);
            if (!_disposed)
            {
                RefreshAll();
            }
        }
    }

    private async Task DeleteItemAsync(TodoItem item)
    {
        if (_disposed || _busyItems.Contains(item.Id))
        {
            return;
        }

        if (!_store.Current.CanWrite)
        {
            SetStatus(_store.Current.HealthDetail ?? Strings.edit_data_not_writable.CurrentValue, BannerTone.Error);
            RefreshAll();
            return;
        }

        _busyItems.Add(item.Id);
        RebuildList();
        try
        {
            await Task.Run(() => _store.Delete(item.Id, item.Revision, _layoutCts.Token));
            if (_disposed)
            {
                return;
            }

            if (_pendingDeleteId == item.Id)
            {
                _pendingDeleteId = null;
            }

            SetStatus(Strings.task_deleted.CurrentValue, BannerTone.Success);
            RefreshAll();
        }
        catch (OperationCanceledException)
        {
        }
        catch (TodoStoreException ex)
        {
            if (!_disposed)
            {
                if (ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound)
                {
                    if (_pendingDeleteId == item.Id)
                    {
                        _pendingDeleteId = null;
                    }

                    SetStatus(Strings.task_modified_refreshed.CurrentValue, BannerTone.Warning);
                }
                else
                {
                    SetStatus(ex.Message, BannerTone.Error);
                }

                RefreshAll();
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"删除任务失败：{ex.GetType().Name}");
            if (!_disposed)
            {
                SetStatus(Strings.delete_failed.CurrentValue, BannerTone.Error);
                RefreshAll();
            }
        }
        finally
        {
            _busyItems.Remove(item.Id);
            if (!_disposed)
            {
                RefreshAll();
            }
        }
    }

    private void TryFocus(Control control)
    {
        try
        {
            control.Focus();
        }
        catch (Exception)
        {
            // 控件尚未挂载到可视树时忽略焦点请求。
        }
    }

    private static bool SameInstant(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Value.UtcTicks == right.Value.UtcTicks;
    }

    internal sealed class EditState
    {
        public required Guid ItemId { get; init; }

        public required int ExpectedRevision { get; set; }

        public required string OriginalTitle { get; init; }

        public required DateTimeOffset? OriginalRemindAtUtc { get; init; }

        public required string Title { get; set; }

        public required string DateText { get; set; }

        public required string TimeText { get; set; }

        public required string InitialDateText { get; init; }

        public required string InitialTimeText { get; init; }

        public string? Error { get; set; }

        public bool Busy { get; set; }
    }
}
