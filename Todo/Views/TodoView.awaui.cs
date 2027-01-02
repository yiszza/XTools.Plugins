using System.Globalization;
using AwAUI.UI;
using XTools.Contracts;
using Todo.Services;
using Todo.Localization;

namespace Todo.Views;

/// <summary>待办列表面板 AwAUI 视图；节点定义在 TodoView.awaui，样式在 Styles/Todo.css。</summary>
public partial class TodoView : Component
{
    private readonly ILayoutContext _context;
    private readonly IUiDispatcher _dispatcher;
    private readonly TodoStore _store;
    private readonly ReminderScheduler? _scheduler;
    private readonly TimeProvider _timeProvider;
    private readonly IPluginLogger _log;
    private readonly CancellationTokenSource _layoutCts;
    private readonly List<TodoRowData> _rows = new();
    private readonly HashSet<Guid> _busyItems = new();
    private readonly Ref<Element> _addTitleRef = new();
    private readonly Ref<Element> _editTitleRef = new();

    private string _addTitle = string.Empty, _addDate = string.Empty, _addTime = string.Empty;
    private string _addHintText = string.Empty;
    private bool _addHintVisible;
    private string _addErrorText = string.Empty;
    private bool _addErrorVisible, _addKeepPlainVisible;
    private string _unfinishedLabel = string.Empty, _todayLabel = string.Empty, _completedLabel = string.Empty;
    private bool _healthVisible, _reloadVisible, _reloadEnabled = true;
    private string _healthText = string.Empty;
    private BannerTone _healthTone = BannerTone.Info;
    private bool _recoveredVisible, _persistVisible, _statusVisible;
    private string _persistText = string.Empty, _statusText = string.Empty;
    private BannerTone _statusTone = BannerTone.Info;
    private bool _emptyExamples, _listMessageVisible;
    private string _listMessage = string.Empty;

    private TodoTab _selectedTab = TodoTab.Unfinished;
    private string _filterText = string.Empty;
    private string? _draftError;
    private bool _draftCanKeepPlain;
    private bool _addPendingInvalid;
    private bool _addBusy;
    private bool _settingAddFields;
    private int? _draftRelativeMinutes;
    private string? _prefillTitle, _prefillDate, _prefillTime;
    private EditState? _editing;
    private Guid? _pendingDeleteId;
    private string? _statusMessage;
    private bool _reloadBusy;
    private bool _disposed;

    internal TodoView(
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
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        PluginStyles.EnsureRegistered();

        ApplyLauncherArgument(launcherArgument);
        _store.Changed += OnStoreChanged;
        if (_scheduler is not null) _scheduler.PersistenceWarningChanged += OnPersistenceWarningChanged;
        _ = RunOverdueLoopAsync();
        RefreshAll();
        ScheduleInitialFocus();
    }

    public Node RenderNodes() => Build();
    internal Action? RefreshRequested { get; set; }
    public string? SearchBoxPlaceholder => Strings.filter_placeholder.CurrentValue;
    internal TodoTab SelectedTab => _selectedTab;
    internal string FilterText => _filterText;
    internal IReadOnlyList<TodoRowData> Rows => _rows;
    internal EditState? Editing => _editing;
    internal string StatusMessage => _statusMessage ?? string.Empty;
    internal string AddTitle => _addTitle;
    internal string AddDate => _addDate;
    internal string AddTime => _addTime;
    internal string AddError => _addErrorText;
    internal bool IsAddBusy => _addBusy;
    internal bool IsDisposed => _disposed;
    internal string UnfinishedLabel => _unfinishedLabel;
    internal string TodayLabel => _todayLabel;
    internal string CompletedLabel => _completedLabel;
    internal bool CanAddEdit => _store.Current.CanWrite && !_addBusy;

    private void RequestRender()
    {
        if (!_disposed) RefreshRequested?.Invoke();
    }

    internal void OnSearchTextChanged(string text)
    {
        if (_disposed) return;
        _filterText = text?.Trim() ?? string.Empty;
        RebuildList();
    }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        _store.Changed -= OnStoreChanged;
        if (_scheduler is not null) _scheduler.PersistenceWarningChanged -= OnPersistenceWarningChanged;
        try { _layoutCts.Cancel(); } catch (ObjectDisposedException) { }
        _layoutCts.Dispose();
        _editing = null;
        _rows.Clear();
        RefreshRequested = null;
    }

    internal void SelectTab(TodoTab tab)
    {
        if (_disposed || _selectedTab == tab) return;
        _selectedTab = tab;
        _pendingDeleteId = null;
        if (_editing is not null && tab == TodoTab.Completed) _editing = null;
        UpdateTabs();
        RebuildList();
    }

    private void UpdateTabs()
    {
        var snapshot = _store.Current;
        var today = _timeProvider.GetLocalNow().Date;
        var timeZone = _timeProvider.LocalTimeZone;
        var unfinished = 0; var todayCount = 0; var completed = 0;
        foreach (var item in snapshot.Items)
        {
            if (item.CompletedUtc is not null) { completed++; continue; }
            unfinished++;
            if (item.RemindAtUtc is { } remind && TimeZoneInfo.ConvertTime(remind, timeZone).Date == today) todayCount++;
        }
        _unfinishedLabel = string.Format(Strings.tab_unfinished.CurrentValue, unfinished);
        _todayLabel = string.Format(Strings.tab_today.CurrentValue, todayCount);
        _completedLabel = string.Format(Strings.tab_completed.CurrentValue, completed);
    }

    private string TabClass(TodoTab tab) => _selectedTab == tab ? "td-tab is-selected" : "td-tab";
    private string UnfinishedClass => TabClass(TodoTab.Unfinished);
    private string TodayClass => TabClass(TodoTab.Today);
    private string CompletedClass => TabClass(TodoTab.Completed);

    private void RefreshAll()
    {
        if (_disposed) return;
        UpdateTabs();
        UpdateBanners();
        RebuildList();
        RequestRender();
    }

    private string HealthBannerClass => _healthTone switch
    {
        BannerTone.Warning => "td-banner td-banner-warning",
        BannerTone.Error => "td-banner td-banner-error",
        _ => "td-banner td-banner-info",
    };

    private string StatusBannerClass => _statusTone switch
    {
        BannerTone.Success => "td-banner td-banner-success",
        BannerTone.Warning => "td-banner td-banner-warning",
        BannerTone.Error => "td-banner td-banner-error",
        _ => "td-banner td-banner-info",
    };

    private void UpdateBanners()
    {
        var snapshot = _store.Current;
        if (!snapshot.IsLoaded)
        {
            _healthTone = BannerTone.Info;
            _healthText = Strings.loading_data.CurrentValue;
            _reloadVisible = false;
            _healthVisible = true;
        }
        else if (snapshot.Health == TodoStoreHealth.Corrupted)
        {
            _healthTone = BannerTone.Error;
            _healthText = snapshot.HealthDetail ?? Strings.health_corrupt_readonly.CurrentValue;
            _reloadVisible = true;
            _reloadEnabled = !_reloadBusy;
            _healthVisible = true;
        }
        else if (snapshot.Health == TodoStoreHealth.UnsupportedVersion)
        {
            _healthTone = BannerTone.Warning;
            _healthText = snapshot.HealthDetail ?? Strings.health_unsupported_version.CurrentValue;
            _reloadVisible = true;
            _reloadEnabled = !_reloadBusy;
            _healthVisible = true;
        }
        else
        {
            _healthVisible = false;
        }

        _recoveredVisible = snapshot.IsLoaded && snapshot.Health == TodoStoreHealth.Healthy && snapshot.RecoveredFromBackup;
        var warning = _scheduler?.PersistenceWarning;
        _persistVisible = !string.IsNullOrEmpty(warning);
        _persistText = warning ?? string.Empty;
        UpdateStatusBanner();
        RequestRender();
    }

    private void UpdateStatusBanner()
    {
        _statusVisible = !string.IsNullOrEmpty(_statusMessage);
        _statusText = _statusMessage ?? string.Empty;
        RequestRender();
    }

    private void SetStatus(string message, BannerTone tone)
    {
        _statusMessage = message;
        _statusTone = tone;
        UpdateStatusBanner();
    }

    internal async Task ReloadAsync()
    {
        if (_disposed || _reloadBusy) return;
        _reloadBusy = true;
        _reloadEnabled = false;
        try
        {
            await Task.Run(() => _store.Reload(_layoutCts.Token));
            if (_disposed) return;
            SetStatus(Strings.data_reloaded.CurrentValue, BannerTone.Info);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.Warn($"重新加载待办数据失败：{ex.GetType().Name}");
            if (!_disposed) SetStatus(Strings.reload_failed.CurrentValue, BannerTone.Error);
        }
        finally
        {
            _reloadBusy = false;
            if (!_disposed) RefreshAll();
        }
    }

    private string[] Examples =>
    [
        Strings.example_1.CurrentValue, Strings.example_2.CurrentValue,
        Strings.example_3.CurrentValue, Strings.example_4.CurrentValue,
        string.Format(Strings.example_5.CurrentValue, _timeProvider.GetLocalNow().Year + 1),
    ];

    private bool CanUseExample => CanAddEdit && _addTitle.Length == 0 && _addDate.Length == 0 && _addTime.Length == 0;

    private void UseExample(string example)
    {
        if (_disposed || !CanUseExample || !DraftParser.TryExtractLauncherArgument(example, out var argument)) return;
        ClearAddDraft();
        ApplyLauncherArgument(argument);
        FocusAddTitle();
    }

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
                    _addTitle = parsed.Title;
                    if (parsed.RelativeMinutes is { } minutes)
                    {
                        _draftRelativeMinutes = minutes;
                        var preview = parsed.LocalRemindDateTime ?? DateTime.SpecifyKind(_timeProvider.GetLocalNow().DateTime, DateTimeKind.Unspecified).AddMinutes(minutes);
                        _addDate = preview.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        _addTime = preview.ToString("HH:mm", CultureInfo.InvariantCulture);
                        _addHintText = string.Format(Strings.relative_preview.CurrentValue, minutes, preview.ToString("HH:mm", CultureInfo.InvariantCulture));
                        _addHintVisible = true;
                    }
                    else if (parsed.LocalRemindDateTime is { } local)
                    {
                        _addDate = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        _addTime = local.ToString("HH:mm", CultureInfo.InvariantCulture);
                    }

                    break;
                case DraftKind.Expired:
                    _addTitle = parsed.Title;
                    if (parsed.LocalRemindDateTime is { } expiredLocal)
                    {
                        _addDate = expiredLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        _addTime = expiredLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
                    }

                    _draftError = parsed.Message;
                    _draftCanKeepPlain = false;
                    _addPendingInvalid = false;
                    break;
                case DraftKind.Invalid:
                    // 疑似时间但无效时保留完整草稿，提示修正，并可选择按普通文本保留。
                    _addTitle = argument.Trim();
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

        _prefillTitle = _addTitle ?? string.Empty;
        _prefillDate = _addDate ?? string.Empty;
        _prefillTime = _addTime ?? string.Empty;
        UpdateAddHintAndError();
    }

    private void OnAddTitleInput(InputEvent e) => SetAddTitle(e.Value);
    private void OnAddDateInput(InputEvent e) => SetAddDate(e.Value);
    private void OnAddTimeInput(InputEvent e) => SetAddTime(e.Value);

    internal void SetAddTitle(string text)
    {
        var wasEmpty = _addTitle.Length == 0;
        _addTitle = text ?? string.Empty;
        if (_emptyExamples && wasEmpty != (_addTitle.Length == 0)) RequestRender();
        if (_settingAddFields || _disposed) return;
        if (_prefillTitle is not null)
        {
            if (string.Equals(_addTitle, _prefillTitle, StringComparison.Ordinal)) return;
            _prefillTitle = null;
        }
        if (_addPendingInvalid && !_draftCanKeepPlain) { _addPendingInvalid = false; _draftError = null; UpdateAddErrorUi(); }
        else if (!_addPendingInvalid && _draftError is not null) { _draftError = null; UpdateAddErrorUi(); }
    }

    internal void SetAddDate(string text) => SetAddDateOrTime(date: text, time: null);
    internal void SetAddTime(string text) => SetAddDateOrTime(date: null, time: text);

    private void SetAddDateOrTime(string? date, string? time)
    {
        if (date is not null) _addDate = date;
        if (time is not null) _addTime = time;
        if (_settingAddFields || _disposed) return;
        if (_prefillDate is not null &&
            string.Equals(_addDate, _prefillDate, StringComparison.Ordinal) &&
            string.Equals(_addTime, _prefillTime ?? string.Empty, StringComparison.Ordinal)) return;

        _prefillDate = null; _prefillTime = null; _draftRelativeMinutes = null;
        _addHintVisible = false; _addHintText = string.Empty;
        if (!string.IsNullOrWhiteSpace(_addDate) || !string.IsNullOrWhiteSpace(_addTime))
        {
            _addPendingInvalid = false;
            _draftCanKeepPlain = false;
        }
        if (!_addPendingInvalid && _draftError is not null) _draftError = null;
        UpdateAddErrorUi();
    }

    private void OnAddFieldKeyDown(KeyEvent e)
    {
        if (e.Key == "Enter")
        {
            e.PreventDefault();
            e.StopPropagation();
            _ = SubmitAddAsync();
        }
    }

    private void OnAddRemoveClick(PointerEvent e) => RemoveAddReminder();
    private void OnKeepPlainClick(PointerEvent e) => KeepPlain();
    private void OnAddSaveClick(PointerEvent e) => _ = SubmitAddAsync();

    internal void RemoveAddReminder()
    {
        if (_disposed || _addBusy) return;
        _addDate = string.Empty; _addTime = string.Empty;
        _draftRelativeMinutes = null; _addHintVisible = false; _addHintText = string.Empty;
        _prefillTitle = null; _prefillDate = null; _prefillTime = null;
        _addPendingInvalid = false; _draftCanKeepPlain = false; _draftError = null;
        UpdateAddErrorUi();
    }

    internal void KeepPlain()
    {
        if (_disposed || _addBusy) return;
        _addPendingInvalid = false; _draftCanKeepPlain = false; _draftError = null;
        _draftRelativeMinutes = null; _prefillDate = null; _prefillTime = null;
        _addDate = string.Empty; _addTime = string.Empty;
        _addHintVisible = false; _addHintText = string.Empty;
        UpdateAddErrorUi();
        FocusAddTitle();
    }

    internal async Task SubmitAddAsync()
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

        var title = (_addTitle ?? string.Empty).Trim();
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
            var fields = DraftParser.ResolveDateFields(_addDate, _addTime, _timeProvider);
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
            FocusAddTitle();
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

    private void UpdateAddControlsEnabled() => RequestRender();

    private void ClearAddDraft()
    {
        _addTitle = string.Empty; _addDate = string.Empty; _addTime = string.Empty;
        _draftRelativeMinutes = null; _addPendingInvalid = false; _draftCanKeepPlain = false; _draftError = null;
        _prefillTitle = null; _prefillDate = null; _prefillTime = null;
        _addHintText = string.Empty; _addHintVisible = false;
        UpdateAddErrorUi();
    }

    private void ClearStatus()
    {
        if (_statusMessage is null) return;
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
        _addHintVisible = _draftRelativeMinutes is not null;
        UpdateAddErrorUi();
    }

    private void UpdateAddErrorUi()
    {
        var hasError = !string.IsNullOrEmpty(_draftError);
        _addErrorText = hasError ? _draftError! : string.Empty;
        _addErrorVisible = hasError;
        _addKeepPlainVisible = hasError && _draftCanKeepPlain;
        RequestRender();
    }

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
        if (_disposed) return;
        if (_dispatcher.CheckAccess()) UpdateBanners();
        else _dispatcher.Post(() => { if (!_disposed) UpdateBanners(); });
    }

    private async Task RunOverdueLoopAsync()
    {
        var token = _layoutCts.Token;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                _dispatcher.Post(() =>
                {
                    if (_disposed || _editing is not null) return;
                    UpdateTabs();
                    RebuildList();
                });
            }
        }
        catch (OperationCanceledException) { }
    }

    private void RebuildList()
    {
        if (_disposed) return;
        _rows.Clear();
        _listMessageVisible = false;
        _emptyExamples = false;

        var snapshot = _store.Current;
        if (!snapshot.IsLoaded)
        {
            SetListMessage(Strings.loading_data.CurrentValue, false);
            return;
        }
        if (snapshot.Health != TodoStoreHealth.Healthy)
        {
            SetListMessage(Strings.list_not_writable_reload.CurrentValue, false);
            return;
        }

        var nowUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var today = _timeProvider.GetLocalNow().Date;
        var timeZone = _timeProvider.LocalTimeZone;
        var items = FilterAndSort(snapshot.Items, _selectedTab, _filterText, nowUtc, timeZone, today);

        if (_editing is { } editing && items.TrueForAll(i => i.Id != editing.ItemId))
        {
            var editingItem = snapshot.Find(editing.ItemId);
            if (editingItem is not null && editingItem.CompletedUtc is null) items.Insert(0, editingItem);
        }

        if (items.Count == 0)
        {
            if (snapshot.Items.Count == 0) SetListMessage(Strings.empty_no_todos.CurrentValue, true);
            else if (_filterText.Length > 0) SetListMessage(Strings.empty_no_match.CurrentValue, false);
            else
            {
                var message = _selectedTab switch
                {
                    TodoTab.Today => Strings.empty_today.CurrentValue,
                    TodoTab.Completed => Strings.empty_completed.CurrentValue,
                    _ => Strings.empty_unfinished.CurrentValue,
                };
                SetListMessage(message, false);
            }
            return;
        }

        foreach (var item in items) _rows.Add(BuildRowData(item, nowUtc, timeZone));
        RequestRender();
    }

    private void SetListMessage(string message, bool examples)
    {
        _listMessage = message;
        _listMessageVisible = true;
        _emptyExamples = examples;
        RequestRender();
    }

    private TodoRowData BuildRowData(TodoItem item, DateTimeOffset nowUtc, TimeZoneInfo timeZone)
    {
        if (_editing is { } edit && edit.ItemId == item.Id)
        {
            return new TodoRowData { Item = item, Editing = true, Edit = edit, Busy = edit.Busy };
        }

        var completed = item.CompletedUtc is not null;
        var overdue = !completed && item.RemindAtUtc is { } r && r <= nowUtc;
        var subtitle = BuildSubtitle(item, nowUtc, completed, timeZone);
        return new TodoRowData
        {
            Item = item,
            CanWrite = _store.Current.CanWrite,
            Completed = completed,
            Overdue = overdue,
            Busy = _busyItems.Contains(item.Id),
            ConfirmingDelete = _pendingDeleteId == item.Id,
            Subtitle = subtitle.Text,
            SubtitleTone = subtitle.Tone,
        };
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

    private (string Text, string Tone, bool Bold) BuildSubtitle(TodoItem item, DateTimeOffset nowUtc, bool completed, TimeZoneInfo timeZone)
    {
        if (completed && item.CompletedUtc is { } completedUtc)
            return (string.Format(Strings.completed_at.CurrentValue, FormatLocal(completedUtc, timeZone)), "muted", false);
        if (item.RemindAtUtc is not { } remind) return (Strings.no_reminder.CurrentValue, "muted", false);
        var formatted = FormatLocal(remind, timeZone);
        if (remind <= nowUtc) return (string.Format(Strings.overdue.CurrentValue, formatted), "overdue", true);
        return (string.Format(Strings.reminder.CurrentValue, formatted), "accent", false);
    }

    private static string FormatLocal(DateTimeOffset utc, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTime(utc, timeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private void ClearEditError(EditState edit)
    {
        if (edit.Error is null) return;
        edit.Error = null;
        RequestRender();
    }

    internal void BeginEditById(Guid itemId)
    {
        var item = _store.Current.Find(itemId);
        if (item is not null) BeginEdit(item);
    }

    private void BeginEdit(TodoItem item)
    {
        if (_disposed || item.CompletedUtc is not null || !_store.Current.CanWrite || _busyItems.Contains(item.Id)) return;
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
        _dispatcher.Post(() =>
        {
            if (!_disposed && _editing?.ItemId == item.Id && _editTitleRef.Current is InputElement input)
            {
                try { input.Focus(); input.SelectAll(); } catch { }
            }
        });
    }

    internal void CancelEdit()
    {
        if (_disposed || _editing is not { Busy: false }) return;
        _editing = null;
        RebuildList();
    }

    internal void RemoveEditReminder()
    {
        if (_disposed || _editing is not { Busy: false } edit) return;
        edit.DateText = string.Empty;
        edit.TimeText = string.Empty;
        ClearEditError(edit);
        FocusEditTitle();
    }

    internal void SetEditTitle(string value) { if (_editing is { } edit) { edit.Title = value; ClearEditError(edit); } }
    internal void SetEditDate(string value) { if (_editing is { } edit) { edit.DateText = value; ClearEditError(edit); } }
    internal void SetEditTime(string value) { if (_editing is { } edit) { edit.TimeText = value; ClearEditError(edit); } }

    internal async Task SubmitEditAsync()
    {
        if (_disposed || _editing is not { } edit || edit.Busy) return;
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
        if (!ReferenceEquals(_editing, edit)) return;
        RequestRender();
    }

    private void UpdateEditControlsEnabled(EditState edit, bool enabled)
    {
        if (!ReferenceEquals(_editing, edit)) return;
        RequestRender();
    }

    internal void RequestDelete(Guid itemId)
    {
        if (_disposed || _busyItems.Contains(itemId)) return;
        _pendingDeleteId = itemId;
        RebuildList();
    }

    internal void CancelDelete(Guid itemId)
    {
        if (_disposed || _busyItems.Contains(itemId)) return;
        if (_pendingDeleteId == itemId) _pendingDeleteId = null;
        RebuildList();
    }

    internal async Task CompleteItemAsync(TodoItem item)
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

    internal async Task RestoreItemAsync(TodoItem item)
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

    internal async Task DeleteItemAsync(TodoItem item)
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

    private void OnUnfinishedClick(PointerEvent e) => SelectTab(TodoTab.Unfinished);
    private void OnTodayClick(PointerEvent e) => SelectTab(TodoTab.Today);
    private void OnCompletedTabClick(PointerEvent e) => SelectTab(TodoTab.Completed);
    private void OnReloadClick(PointerEvent e) => _ = ReloadAsync();

    private void OnCompleteToggle(TodoRowData row, bool? value)
    {
        if (value is not { } isChecked || isChecked == row.Completed) return;
        if (row.Completed) _ = RestoreItemAsync(row.Item); else _ = CompleteItemAsync(row.Item);
    }

    private void OnBeginEditClick(TodoRowData row, PointerEvent e) => BeginEdit(row.Item);
    private void OnDeleteClick(TodoRowData row, PointerEvent e) => RequestDelete(row.ItemId);
    private void OnConfirmDeleteClick(TodoRowData row, PointerEvent e) => _ = DeleteItemAsync(row.Item);
    private void OnCancelDeleteClick(TodoRowData row, PointerEvent e) => CancelDelete(row.ItemId);
    private void OnRestoreClick(TodoRowData row, PointerEvent e) => _ = RestoreItemAsync(row.Item);

    private void OnEditSaveClick(PointerEvent e) => _ = SubmitEditAsync();
    private void OnEditCancelClick(PointerEvent e) => CancelEdit();
    private void OnEditRemoveClick(PointerEvent e) => RemoveEditReminder();

    private void OnEditKeyDown(KeyEvent e)
    {
        if (e.Key == "Enter")
        {
            e.PreventDefault();
            e.StopPropagation();
            _ = SubmitEditAsync();
        }
    }

    private void FocusAddTitle() { try { (_addTitleRef.Current as InputElement)?.Focus(); } catch { } }
    private void FocusEditTitle() { try { (_editTitleRef.Current as InputElement)?.Focus(); } catch { } }

    private void ScheduleInitialFocus()
    {
        _dispatcher.Post(() => FocusAddTitle());
        _dispatcher.Post(() => { if (!_disposed) FocusAddTitle(); });
    }
}
