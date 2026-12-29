using System.Globalization;
using AwAUI.Platform;
using AwAUI.UI;
using XTools.Contracts;
using Bookmarks.Services;
using Bookmarks.Localization;

namespace Bookmarks.Views;

internal enum BookmarkFormMode
{
    Add,
    Edit,
    Copy,
}

/// <summary>网址管理面板 AwAUI 视图；界面标记在 BookmarksView.awaui，样式在 Styles/Bookmarks.css。</summary>
public partial class BookmarksView : Component
{
    internal const int PageSize = 100;

    private const string AllFilter = "all";
    private const string CustomFilter = "custom";
    private const string SourcePrefix = "source:";

    private readonly ILayoutContext _context;
    private readonly BookmarkStore _store;
    private readonly IPluginLogger _log;
    private readonly CancellationTokenSource _layoutCts;
    private readonly List<SourceFilterRow> _sourceRows = new();
    private readonly List<BannerModel> _banners = new();
    private readonly List<ListEntry> _listEntries = new();

    private readonly Ref<Element> _rootRef = new();
    private readonly Ref<Element> _formTitleRef = new();
    private string _filterText = string.Empty;
    private string _selectedFilter = AllFilter;
    private int _pageLimit = PageSize;
    private int _filteredItemCount;
    private FormState? _form;
    private bool _focusFormOnRebuild;
    private PreviewState? _preview;
    private bool _importBusy;
    private bool _busy;
    private string? _bannerMessage;
    private BannerTone _bannerTone = BannerTone.Info;
    private (string Path, string? RefreshSourceId)? _retryImport;
    private (string Path, string? RefreshSourceId)? _lastImportRequest;
    private string? _pendingRemoveSourceId;
    private CancellationTokenSource? _importCts;
    private int _importVersion;
    private bool _disposed;

    private string _headerTitle = string.Empty, _headerSubtitle = string.Empty, _snapshotTime = string.Empty;
    private bool _hasLoadMore;
    private string _loadMoreInfo = string.Empty;
    private bool _hasEmptyState;
    private string _emptyTitle = string.Empty, _emptyMessage = string.Empty;

    internal BookmarksView(ILayoutContext context, BookmarkStore store, ManageCommand command)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(command);
        PluginStyles.EnsureRegistered();

        _context = context;
        _store = store;
        _log = context.Plugin.Log;
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        if (command.OpenAddForm)
        {
            _form = new FormState { Mode = BookmarkFormMode.Add, Url = command.UrlPrefill ?? string.Empty };
            _focusFormOnRebuild = true;
        }

        RebuildData();
    }

    internal Func<Task<string?>>? FilePickerOverride { get; set; }


    internal IReadOnlyList<SourceFilterRow> SourceRows => _sourceRows;

    internal string SelectedFilterKey => _selectedFilter;

    internal string FilterText => _filterText;

    internal int FilteredItemCount => _filteredItemCount;

    internal bool IsBusy => _busy;

    internal bool IsImportBusy => _importBusy;
    private bool CanManageSource => !_busy && !_importBusy && GetSelectedImportedSource() is not null;

    internal string? BannerMessage => _bannerMessage;

    internal bool PreviewOpen => _preview is not null;

    internal int PreviewValidCount => _preview?.Preview.ValidCount ?? 0;

    internal int PreviewSkippedCount => _preview?.Preview.SkippedCount ?? 0;

    internal string PreviewReplaceText => _preview is null
        ? string.Empty
        : _preview.Preview.IsReplacement
            ? Strings.bookmarks_bookmarks_layout_210.CurrentValue + _preview.Preview.ReplacingLabel
            : Strings.bookmarks_bookmarks_layout_209.CurrentValue + _preview.Preview.TargetLabel;

    internal bool PreviewRequiresEmptyConfirmation => _preview?.Preview.IsEmpty ?? false;

    internal bool PreviewEmptyAcknowledged => _preview?.EmptyAcknowledged ?? false;

    internal BookmarkFormMode? FormMode => _form?.Mode;

    internal string? FormItemId => _form?.Mode == BookmarkFormMode.Edit ? _form.ItemId : null;


    public void OnSearchTextChanged(string text)
    {
        if (_disposed)
        {
            return;
        }

        if (!_context.Dispatcher.CheckAccess())
        {
            _context.Dispatcher.Post(() =>
            {
                if (!_disposed)
                {
                    ApplyFilter(text);
                }
            });
            return;
        }

        ApplyFilter(text);
    }

    internal void BeginAddForm(string? urlPrefill = null)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _form = new FormState
        {
            Mode = BookmarkFormMode.Add,
            Url = urlPrefill ?? string.Empty,
        };
        _focusFormOnRebuild = true;
        RebuildData();
    }

    internal void BeginEditForm(string itemId)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        var snapshot = _store.Current;
        if (!snapshot.TryGetItem(itemId, out var item) || !item.IsCustom)
        {
            return;
        }

        _form = new FormState
        {
            Mode = BookmarkFormMode.Edit,
            ItemId = item.Id,
            Title = item.Title,
            Url = item.Url,
            Alias = item.Alias ?? string.Empty,
            Folder = item.Folder,
            Pinned = item.Pinned,
        };
        _focusFormOnRebuild = true;
        RebuildData();
    }

    internal void BeginCopyForm(string itemId)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        var snapshot = _store.Current;
        if (!snapshot.TryGetItem(itemId, out var item))
        {
            return;
        }

        _form = new FormState
        {
            Mode = BookmarkFormMode.Copy,
            ItemId = item.Id,
            SourceItemId = item.Id,
            Title = item.Title,
            Url = item.Url,
            Alias = string.Empty,
            Folder = item.Folder,
            Pinned = false,
        };
        _focusFormOnRebuild = true;
        RebuildData();
    }

    internal void CancelForm()
    {
        if (_disposed || _busy || _form is null)
        {
            return;
        }

        _form = null;
        RebuildData();
    }

    internal void SelectFilter(string key)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        _selectedFilter = key;
        _pageLimit = PageSize;
        RebuildData();
    }

    internal void LoadMore()
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        _pageLimit += PageSize;
        RebuildData();
    }

    internal async Task StartImportFromPathAsync(string path, string? refreshSourceId = null)
    {
        if (_disposed || _busy)
        {
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        var version = ++_importVersion;
        try
        {
            _importCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_layoutCts.Token);
        _importCts = cts;
        _importBusy = true;
        _preview = null;
        _pendingRemoveSourceId = null;
        _bannerMessage = null;
        _retryImport = null;
        _lastImportRequest = (path, refreshSourceId);
        RebuildData();

        try
        {
            var result = await Task.Run(
                () => ChromiumReader.ReadFileAsync(path, cancellationToken: cts.Token),
                cts.Token).ConfigureAwait(true);

            if (_disposed || version != _importVersion)
            {
                return;
            }

            _importBusy = false;
            if (!result.Success || result.Data is null)
            {
                _preview = null;
                _bannerMessage = result.Message ?? Strings.bookmarks_bookmarks_layout_208.CurrentValue;
                _bannerTone = BannerTone.Error;
                _retryImport = (path, refreshSourceId);
                RebuildData();
                return;
            }

            var preview = _store.PrepareImportPreview(result.Data);
            _preview = new PreviewState(preview, EmptyAcknowledged: false);
            _bannerMessage = null;
            _bannerTone = BannerTone.Info;
            _retryImport = null;
            RebuildData();
        }
        catch (OperationCanceledException)
        {
            if (_disposed || version != _importVersion)
            {
                return;
            }

            _importBusy = false;
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_207.CurrentValue;
            _bannerTone = BannerTone.Info;
            _retryImport = (path, refreshSourceId);
            RebuildData();
        }
        catch (Exception ex)
        {
            if (_disposed || version != _importVersion)
            {
                return;
            }

            _log.Warn($"读取书签文件失败：{ex.GetType().Name}");
            _importBusy = false;
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_206.CurrentValue;
            _bannerTone = BannerTone.Error;
            _retryImport = (path, refreshSourceId);
            RebuildData();
        }
        finally
        {
            if (ReferenceEquals(_importCts, cts))
            {
                _importCts = null;
            }

            cts.Dispose();
        }
    }

    internal void CancelImport()
    {
        if (_disposed)
        {
            return;
        }

        if (_importBusy)
        {
            _importVersion++;
            try
            {
                _importCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _importBusy = false;
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_205.CurrentValue;
            _bannerTone = BannerTone.Info;
            _retryImport = _lastImportRequest;
            RebuildData();
            return;
        }

        if (_preview is not null)
        {
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_204.CurrentValue;
            _bannerTone = BannerTone.Info;
            _retryImport = _lastImportRequest;
            RebuildData();
        }
    }

    internal async Task RefreshSelectedSourceAsync()
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        var source = GetSelectedImportedSource();
        if (source is null)
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_203.CurrentValue;
            _bannerTone = BannerTone.Info;
            RebuildData();
            return;
        }

        await StartImportFromPathAsync(source.Path, source.Id).ConfigureAwait(true);
    }

    internal void BeginRemoveSelectedSource()
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        var source = GetSelectedImportedSource();
        if (source is null)
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_202.CurrentValue;
            _bannerTone = BannerTone.Info;
            RebuildData();
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _pendingRemoveSourceId = source.Id;
        RebuildData();
    }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        _importVersion++;
        _busy = false;
        _importBusy = false;
        try { _layoutCts.Cancel(); } catch (ObjectDisposedException) { }
        try { _importCts?.Cancel(); } catch (ObjectDisposedException) { }
        _importCts?.Dispose();
        _importCts = null;
        _layoutCts.Dispose();
        _sourceRows.Clear();
        _banners.Clear();
        _listEntries.Clear();
        _form = null;
        _preview = null;
        _retryImport = null;
        _lastImportRequest = null;
        _pendingRemoveSourceId = null;
        RefreshRequested = null;
    }

    private void ApplyFilter(string? text)
    {
        _filterText = text?.Trim() ?? string.Empty;
        _pageLimit = PageSize;
        RebuildData();
    }
    public Node RenderNodes() => Build();

    internal Action? RefreshRequested { get; set; }

    internal IReadOnlyList<BannerModel> Banners => _banners;
    internal IReadOnlyList<ListEntry> ListEntries => _listEntries;
    internal bool HasLoadMore => _hasLoadMore;
    internal string LoadMoreInfo => _loadMoreInfo;
    internal bool HasEmptyState => _hasEmptyState;
    internal string EmptyTitle => _emptyTitle;
    internal string EmptyMessage => _emptyMessage;
    internal bool FormIsEdit => _form?.Mode == BookmarkFormMode.Edit;
    internal bool FormConfirmingDelete => _form is { ConfirmDelete: true, Mode: BookmarkFormMode.Edit };
    internal string FormFrameClass => FormIsEdit ? "bm-form is-edit" : "bm-form";

    internal string FormHeading => _form?.Mode switch
    {
        BookmarkFormMode.Add => Strings.bookmarks_bookmarks_layout_137.CurrentValue,
        BookmarkFormMode.Edit => Strings.bookmarks_bookmarks_layout_136.CurrentValue,
        _ => Strings.bookmarks_bookmarks_layout_135.CurrentValue,
    };

    internal string FormHint => _form?.Mode switch
    {
        BookmarkFormMode.Add => Strings.bookmarks_bookmarks_layout_134.CurrentValue,
        BookmarkFormMode.Edit => Strings.bookmarks_bookmarks_layout_133.CurrentValue,
        _ => Strings.bookmarks_bookmarks_layout_132.CurrentValue,
    };

    internal string FormTitle { get => _form?.Title ?? string.Empty; set { if (_form is not null) _form.Title = value; } }
    internal string FormUrl { get => _form?.Url ?? string.Empty; set { if (_form is not null) _form.Url = value; } }
    internal string FormAlias { get => _form?.Alias ?? string.Empty; set { if (_form is not null) _form.Alias = value; } }
    internal string FormFolder { get => _form?.Folder ?? string.Empty; set { if (_form is not null) _form.Folder = value; } }
    internal bool FormPinned { get => _form?.Pinned == true; set { if (_form is not null) _form.Pinned = value; } }
    internal bool FormHasError => !string.IsNullOrEmpty(_form?.Error);
    internal string FormError => _form?.Error ?? string.Empty;
    internal string FormDeleteWarning => Strings.bookmarks_bookmarks_layout_121.CurrentValue;

    private void RequestRender()
    {
        if (!_disposed) RefreshRequested?.Invoke();
    }

    internal string SearchBoxPlaceholder => Strings.bookmarks_bookmarks_layout_211.CurrentValue;

    private void RebuildData()
    {
        if (_disposed) return;

        _sourceRows.Clear();
        _banners.Clear();
        _listEntries.Clear();

        var snapshot = _store.Current;
        NormalizeSelectedFilter(snapshot);
        var filtered = BuildFilteredItems(snapshot);
        _filteredItemCount = filtered.Count;

        AddSourceRow(AllFilter,
            Strings.bookmarks_bookmarks_layout_201.CurrentValue,
            snapshot.Items.Count,
            snapshot.Sources.Count > 0
                ? string.Format(Strings.bookmarks_bookmarks_layout_200.CurrentValue, snapshot.Sources.Count)
                : Strings.bookmarks_bookmarks_layout_199.CurrentValue);
        AddSourceRow(CustomFilter,
            Strings.bookmarks_bookmarks_layout_198.CurrentValue,
            snapshot.CountItems(null),
            Strings.bookmarks_bookmarks_layout_197.CurrentValue);
        foreach (var source in snapshot.Sources)
        {
            AddSourceRow(SourcePrefix + source.Id,
                source.Browser + " · " + source.Profile,
                snapshot.CountItems(source.Id),
                Strings.bookmarks_bookmarks_layout_196.CurrentValue + FormatLocalShortTime(source.RefreshedUtc));
        }

        BuildHeaderText(snapshot, GetSelectedImportedSource());

        BuildBannersData(snapshot);

        var formBuilt = false;
        if (_form is not null && _form.Mode == BookmarkFormMode.Add)
        {
            _listEntries.Add(new ListEntry());
            formBuilt = true;
        }

        var countToShow = Math.Min(_pageLimit, filtered.Count);
        for (var i = 0; i < countToShow; i++)
        {
            var item = filtered[i];
            if (_form is not null && _form.Mode != BookmarkFormMode.Add &&
                string.Equals(_form.ItemId, item.Id, StringComparison.Ordinal))
            {
                if (!formBuilt)
                {
                    _listEntries.Add(new ListEntry());
                    formBuilt = true;
                }
                continue;
            }

            var row = BuildItemRowData(item, snapshot);
            _listEntries.Add(new ListEntry(row));
        }

        if (_form is not null && !formBuilt)
        {
            _listEntries.Insert(0, new ListEntry());
        }

        _hasLoadMore = filtered.Count > countToShow;
        _loadMoreInfo = _hasLoadMore
            ? string.Format(Strings.bookmarks_bookmarks_layout_160.CurrentValue, countToShow, filtered.Count)
            : string.Empty;
        _hasEmptyState = filtered.Count == 0 && _form is null;
        if (_hasEmptyState)
        {
            var noItemsAtAll = snapshot.Items.Count == 0 && _filterText.Length == 0;
            _emptyTitle = noItemsAtAll
                ? Strings.bookmarks_bookmarks_layout_155.CurrentValue
                : Strings.bookmarks_bookmarks_layout_154.CurrentValue;
            _emptyMessage = noItemsAtAll
                ? Strings.bookmarks_bookmarks_layout_159.CurrentValue
                : Strings.bookmarks_bookmarks_layout_158.CurrentValue;
        }

        if (_focusFormOnRebuild)
        {
            _focusFormOnRebuild = false;
            _context.Dispatcher.Post(() => FocusRef(_formTitleRef));
        }

        RequestRender();
    }

    private void AddSourceRow(string key, string title, int count, string? subtitle)
    {
        var selected = _selectedFilter == key;
        _sourceRows.Add(new SourceFilterRow
        {
            Key = key,
            Title = title,
            Count = count,
            SnapshotSubtitle = subtitle,
            Selected = selected,
        });
    }

    private void BuildHeaderText(BookmarkSnapshot snapshot, BookmarkSource? selectedSource)
    {
        if (string.Equals(_selectedFilter, CustomFilter, StringComparison.Ordinal))
        {
            _headerTitle = Strings.bookmarks_bookmarks_layout_189.CurrentValue;
            _headerSubtitle = string.Format(Strings.bookmarks_bookmarks_layout_188.CurrentValue, snapshot.CountItems(null));
            _snapshotTime = Strings.bookmarks_bookmarks_layout_187.CurrentValue;
        }
        else if (selectedSource is not null)
        {
            _headerTitle = selectedSource.Browser + " · " + selectedSource.Profile;
            _headerSubtitle = string.Format(Strings.bookmarks_bookmarks_layout_186.CurrentValue, snapshot.CountItems(selectedSource.Id));
            _snapshotTime = Strings.bookmarks_bookmarks_layout_185.CurrentValue + FormatLocalFullTime(selectedSource.RefreshedUtc);
        }
        else
        {
            _headerTitle = Strings.bookmarks_bookmarks_layout_184.CurrentValue;
            _headerSubtitle = string.Format(
                Strings.bookmarks_bookmarks_layout_183.CurrentValue,
                snapshot.Items.Count,
                snapshot.CountItems(null),
                snapshot.Items.Count - snapshot.CountItems(null));
            _snapshotTime = snapshot.Sources.Count == 0
                ? Strings.bookmarks_bookmarks_layout_182.CurrentValue
                : Strings.bookmarks_bookmarks_layout_181.CurrentValue + FormatLocalFullTime(snapshot.Sources.Max(s => s.RefreshedUtc));
        }

        if (_filterText.Length > 0)
        {
            _headerSubtitle += string.Format(Strings.bookmarks_bookmarks_layout_180.CurrentValue, _filteredItemCount);
        }

    }

    private void BuildBannersData(BookmarkSnapshot snapshot)
    {
        if (_store.Health != BookmarkStoreHealth.Healthy)
        {
            var detail = _store.HealthDetail ?? Strings.bookmarks_bookmarks_layout_177.CurrentValue;
            _banners.Add(new BannerModel(BannerTone.Warning, detail, Kind: "health"));
        }

        if (_pendingRemoveSourceId is not null && snapshot.FindSource(_pendingRemoveSourceId) is { } source)
        {
            var message = string.Format(
                Strings.bookmarks_bookmarks_layout_176.CurrentValue,
                source.Browser, source.Profile, snapshot.CountItems(source.Id));
            _banners.Add(new BannerModel(
                BannerTone.Warning, message,
                PrimaryText: Strings.bookmarks_bookmarks_layout_175.CurrentValue,
                SecondaryText: Strings.bookmarks_bookmarks_layout_174.CurrentValue,
                PrimaryEnabled: !_busy && !_importBusy,
                SecondaryEnabled: !_busy && !_importBusy,
                Kind: "remove"));
        }

        if (_importBusy)
        {
            _banners.Add(new BannerModel(
                BannerTone.Info, Strings.bookmarks_bookmarks_layout_173.CurrentValue,
                SecondaryText: Strings.bookmarks_bookmarks_layout_172.CurrentValue,
                Kind: "busy"));
        }
        else if (_preview is { } state)
        {
            var preview = state.Preview;
            var summary = string.Format(Strings.bookmarks_bookmarks_layout_170.CurrentValue, preview.ValidCount, preview.SkippedCount);
            var target = preview.IsReplacement
                ? string.Format(Strings.bookmarks_bookmarks_layout_169.CurrentValue, preview.ReplacingLabel)
                : string.Format(Strings.bookmarks_bookmarks_layout_168.CurrentValue, preview.TargetLabel);
            string? warning = preview.IsEmpty
                ? state.EmptyAcknowledged
                    ? Strings.bookmarks_bookmarks_layout_167.CurrentValue
                    : Strings.bookmarks_bookmarks_layout_166.CurrentValue
                : null;
            var confirmText = preview.IsEmpty
                ? state.EmptyAcknowledged
                    ? Strings.bookmarks_bookmarks_layout_165.CurrentValue
                    : Strings.bookmarks_bookmarks_layout_164.CurrentValue
                : Strings.bookmarks_bookmarks_layout_163.CurrentValue;
            _banners.Add(new BannerModel(
                BannerTone.Info, summary, target, warning, confirmText,
                Strings.bookmarks_bookmarks_layout_162.CurrentValue, !_busy, !_busy, Kind: "preview"));
        }

        if (!string.IsNullOrEmpty(_bannerMessage))
        {
            var canRetry = _retryImport is not null;
            _banners.Add(new BannerModel(
                _bannerTone, _bannerMessage,
                PrimaryText: canRetry ? Strings.bookmarks_bookmarks_layout_171.CurrentValue : null,
                PrimaryEnabled: !_busy && !_importBusy,
                Kind: canRetry ? "retry" : "message"));
        }
    }

    private BookmarkRowView BuildItemRowData(BookmarkItem item, BookmarkSnapshot snapshot)
    {
        var source = item.SourceId is null ? null : snapshot.FindSource(item.SourceId);
        var sourceLabel = item.IsCustom
            ? Strings.bookmarks_bookmarks_layout_153.CurrentValue
            : source is null
                ? Strings.bookmarks_bookmarks_layout_152.CurrentValue
                : source.Browser + " · " + source.Profile;
        var folder = Strings.bookmarks_bookmarks_layout_144.CurrentValue
            + (string.IsNullOrEmpty(item.Folder) ? "—" : item.Folder);
        var meta = string.IsNullOrEmpty(item.Alias)
            ? folder + " · " + (item.IsCustom
                ? Strings.bookmarks_bookmarks_layout_146.CurrentValue
                : Strings.bookmarks_bookmarks_layout_147.CurrentValue)
            : folder;
        var pinName = item.Pinned
            ? Strings.bookmarks_bookmarks_layout_142.CurrentValue
            : Strings.bookmarks_bookmarks_layout_141.CurrentValue;

        return new BookmarkRowView
        {
            Item = item,
            MetaText = meta,
            AliasBadgeText = Strings.bookmarks_bookmarks_layout_150.CurrentValue + item.Alias,
            SourceBadgeText = Strings.bookmarks_bookmarks_layout_149.CurrentValue + sourceLabel,
            PinGlyph = item.Pinned ? "\uE77A" : "\uE718",
            PinAria = pinName,
        };
    }

    private void CancelRemoveSourcePrompt()
    {
        _pendingRemoveSourceId = null;
        RebuildData();
    }

    private void BeginDeleteConfirmation()
    {
        if (_form is null) return;
        _form.ConfirmDelete = true;
        _form.Error = null;
        RebuildData();
    }

    private void CancelDeleteConfirmation()
    {
        if (_form is null) return;
        _form.ConfirmDelete = false;
        _form.Error = null;
        RebuildData();
    }

    private void OnHeaderAddClick(PointerEvent e) => BeginAddForm();
    private void OnPickClick(PointerEvent e) => _ = RunSafeAsync(HandlePickFileAsync);
    private void OnLeftRefreshClick(PointerEvent e) => _ = RunSafeAsync(RefreshSelectedSourceAsync);
    private void OnLeftRemoveClick(PointerEvent e) => BeginRemoveSelectedSource();
    private void OnLoadMoreClick(PointerEvent e) => LoadMore();

    private void OnBannerPrimaryClick(BannerModel banner, PointerEvent e)
    {
        switch (banner.Kind)
        {
            case "remove": _ = RunSafeAsync(ConfirmRemoveSourceAsync); break;
            case "preview": _ = RunSafeAsync(ConfirmImportClickAsync); break;
            case "retry": _ = RunSafeAsync(RetryImportAsync); break;
        }
    }

    private void OnBannerSecondaryClick(BannerModel banner, PointerEvent e)
    {
        if (banner.Kind == "remove") CancelRemoveSourcePrompt();
        else if (banner.Kind is "busy" or "preview") CancelImport();
    }

    private void OnFormTitleInput(InputEvent e) { if (_form is not null && !_busy) _form.Title = e.Value; }
    private void OnFormUrlInput(InputEvent e) { if (_form is not null && !_busy) _form.Url = e.Value; }
    private void OnFormAliasInput(InputEvent e) { if (_form is not null && !_busy) _form.Alias = e.Value; }
    private void OnFormFolderInput(InputEvent e) { if (_form is not null && !_busy) _form.Folder = e.Value; }
    private void OnFormPinnedChanged(bool? value) { if (_form is not null && !_busy) { _form.Pinned = value == true; RequestRender(); } }
    private void OnFormSaveClick(PointerEvent e) => _ = RunSafeAsync(SaveFormCoreAsync);
    private void OnFormCancelClick(PointerEvent e) => CancelForm();
    private void OnFormDeleteClick(PointerEvent e) => BeginDeleteConfirmation();
    private void OnFormConfirmDeleteClick(PointerEvent e) => _ = RunSafeAsync(DeleteFormCoreAsync);
    private void OnFormDeleteCancelClick(PointerEvent e) => CancelDeleteConfirmation();
    private void OnFormCopyClick(PointerEvent e) => CopyFormUrl();
    private void OnFormOpenClick(PointerEvent e) => _ = RunSafeAsync(OpenFormUrlAsync);

    private void OnRowEditClick(BookmarkRowView row, PointerEvent e) => BeginEditForm(row.ItemId);
    private void OnRowPinClick(BookmarkRowView row, PointerEvent e) =>
        _ = RunSafeAsync(() => TogglePinAsync(row.ItemId, !row.Item.Pinned));
    private void OnRowSaveCopyClick(BookmarkRowView row, PointerEvent e) => BeginCopyForm(row.ItemId);
    private void OnRowCopyClick(BookmarkRowView row, PointerEvent e) => CopyItemUrl(row.Item);
    private void OnRowOpenClick(BookmarkRowView row, PointerEvent e) =>
        _ = RunSafeAsync(() => OpenSavedItemAsync(row.Item));

    private static void FocusRef(Ref<Element> reference)
    {
        try
        {
            if (reference.Current is InputElement input) input.Focus();
            else reference.Current?.Focus();
        }
        catch { }
    }

    private List<BookmarkItem> BuildFilteredItems(BookmarkSnapshot snapshot)
    {
        IEnumerable<BookmarkItem> query = snapshot.Items;
        if (string.Equals(_selectedFilter, CustomFilter, StringComparison.Ordinal))
        {
            query = query.Where(static item => item.SourceId is null);
        }
        else if (_selectedFilter.StartsWith(SourcePrefix, StringComparison.Ordinal))
        {
            var sourceId = _selectedFilter[SourcePrefix.Length..];
            query = query.Where(item => string.Equals(item.SourceId, sourceId, StringComparison.Ordinal));
        }

        var terms = _filterText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length > 0)
        {
            query = query.Where(item => terms.All(term => MatchesUiFilter(item, term)));
        }

        return query
            .OrderByDescending(static item => item.Pinned)
            .ThenBy(static item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static item => item.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static bool MatchesUiFilter(BookmarkItem item, string term) =>
        item.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        item.Url.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrEmpty(item.Alias) && item.Alias.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        item.Folder.Contains(term, StringComparison.OrdinalIgnoreCase);

    private void NormalizeSelectedFilter(BookmarkSnapshot snapshot)
    {
        if (string.Equals(_selectedFilter, AllFilter, StringComparison.Ordinal) ||
            string.Equals(_selectedFilter, CustomFilter, StringComparison.Ordinal))
        {
            return;
        }

        if (_selectedFilter.StartsWith(SourcePrefix, StringComparison.Ordinal))
        {
            var sourceId = _selectedFilter[SourcePrefix.Length..];
            if (snapshot.FindSource(sourceId) is not null)
            {
                return;
            }
        }

        _selectedFilter = AllFilter;
    }

    private BookmarkSource? GetSelectedImportedSource()
    {
        if (_selectedFilter.StartsWith(SourcePrefix, StringComparison.Ordinal))
        {
            var sourceId = _selectedFilter[SourcePrefix.Length..];
            return _store.Current.FindSource(sourceId);
        }

        return null;
    }

    private async Task HandlePickFileAsync()
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        string? path;
        try
        {
            if (FilePickerOverride is not null)
            {
                path = await FilePickerOverride().ConfigureAwait(true);
            }
            else
            {
                path = await PickBookmarkFileAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                _log.Warn($"打开书签文件选择器失败：{ex.GetType().Name}");
                _bannerMessage = Strings.bookmarks_bookmarks_layout_115.CurrentValue;
                _bannerTone = BannerTone.Error;
                RebuildData();
            }

            return;
        }

        if (_disposed)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_114.CurrentValue;
            _bannerTone = BannerTone.Info;
            RebuildData();
            return;
        }

        await StartImportFromPathAsync(path, refreshSourceId: null).ConfigureAwait(true);
    }

    private async Task<string?> PickBookmarkFileAsync()
    {
        var files = _rootRef.Current?.Root?.Platform?.Files;
        if (files is null || !files.IsSupported)
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_113.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildData();
            return null;
        }

        var result = await files.PickFilesAsync(new FilePickerOptions
        {
            Title = Strings.bookmarks_bookmarks_layout_112.CurrentValue,
            AllowMultiple = false,
            FileTypes =
            {
                new FilePickerFileType(Strings.bookmarks_bookmarks_layout_111.CurrentValue)
                {
                    Patterns = { "Bookmarks", "*.json" },
                },
                new FilePickerFileType(Strings.bookmarks_bookmarks_layout_110.CurrentValue)
                {
                    Patterns = { "*" },
                },
            },
        }, _layoutCts.Token).ConfigureAwait(true);

        if (!result.IsOk || result.Value is null || result.Value.Count == 0) return null;

        var local = result.Value[0].Path;
        if (string.IsNullOrWhiteSpace(local))
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_109.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildData();
            return null;
        }

        return local;
    }

    private async Task RetryImportAsync()
    {
        if (_disposed || _busy || _importBusy || _retryImport is null)
        {
            return;
        }

        var request = _retryImport.Value;
        await StartImportFromPathAsync(request.Path, request.RefreshSourceId).ConfigureAwait(true);
    }

    private async Task ConfirmImportClickAsync()
    {
        if (_disposed || _busy || _preview is null)
        {
            return;
        }

        var state = _preview;
        if (state.Preview.IsEmpty && !state.EmptyAcknowledged)
        {
            _preview = state with { EmptyAcknowledged = true };
            _bannerMessage = Strings.bookmarks_bookmarks_layout_108.CurrentValue;
            _bannerTone = BannerTone.Warning;
            RebuildData();
            return;
        }

        await CommitPreviewAsync(state, state.EmptyAcknowledged).ConfigureAwait(true);
    }

    private async Task CommitPreviewAsync(PreviewState state, bool emptyConfirmed)
    {
        if (_disposed || _busy)
        {
            return;
        }

        if (state.Preview.IsEmpty && !emptyConfirmed)
        {
            _preview = state with { EmptyAcknowledged = true };
            _bannerMessage = Strings.bookmarks_bookmarks_layout_107.CurrentValue;
            _bannerTone = BannerTone.Warning;
            RebuildData();
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _busy = true;
        _preview = state;
        _bannerMessage = null;
        RebuildData();
        var token = _layoutCts.Token;
        try
        {
            var result = await Task.Run(
                () => _store.CommitImportAsync(state.Preview.Data, emptyConfirmed, token),
                token).ConfigureAwait(true);

            if (_disposed) return;

            _preview = null;
            _retryImport = null;
            _lastImportRequest = null;
            _selectedFilter = SourcePrefix + result.Source.Id;
            _pageLimit = PageSize;
            var prefix = result.Replaced ? Strings.bookmarks_bookmarks_layout_106.CurrentValue : Strings.bookmarks_bookmarks_layout_105.CurrentValue;
            _bannerMessage = string.Format(Strings.bookmarks_bookmarks_layout_104.CurrentValue, prefix, result.ValidCount, result.SkippedCount);
            _bannerTone = BannerTone.Success;
        }
        catch (OperationCanceledException)
        {
            if (_disposed) return;

            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_103.CurrentValue;
            _bannerTone = BannerTone.Info;
            _retryImport = _lastImportRequest;
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed) return;

            _bannerMessage = ex.Message;
            _bannerTone = BannerTone.Error;
            if (ex.Kind == BookmarkErrorKind.IoFailure)
            {
                _preview = null;
                _retryImport = _lastImportRequest;
            }
            else if (ex.Kind == BookmarkErrorKind.StorageUnavailable)
            {
                _preview = null;
                _retryImport = null;
            }
        }
        catch (Exception ex)
        {
            if (_disposed) return;

            _log.Warn($"保存导入快照失败：{ex.GetType().Name}");
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_102.CurrentValue;
            _bannerTone = BannerTone.Error;
            _retryImport = _lastImportRequest;
        }
        finally
        {
            _busy = false;
            RebuildData();
        }
    }

    private async Task ConfirmRemoveSourceAsync()
    {
        if (_disposed || _busy || _pendingRemoveSourceId is null)
        {
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            _pendingRemoveSourceId = null;
            RebuildData();
            return;
        }

        var sourceId = _pendingRemoveSourceId;
        _busy = true;
        RebuildData();
        var token = _layoutCts.Token;
        try
        {
            var result = await Task.Run(() => _store.RemoveSourceAsync(sourceId, token), token).ConfigureAwait(true);
            if (_disposed) return;

            if (string.Equals(_selectedFilter, SourcePrefix + sourceId, StringComparison.Ordinal))
            {
                _selectedFilter = AllFilter;
            }

            _bannerMessage = string.Format(Strings.bookmarks_bookmarks_layout_101.CurrentValue, result.RemovedItems);
            _bannerTone = BannerTone.Success;
            _retryImport = null;
        }
        catch (OperationCanceledException)
        {
            if (_disposed) return;

            _bannerMessage = Strings.bookmarks_bookmarks_layout_100.CurrentValue;
            _bannerTone = BannerTone.Info;
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed) return;

            _bannerMessage = ex.Message;
            _bannerTone = BannerTone.Error;
        }
        catch (Exception ex)
        {
            if (_disposed) return;

            _log.Warn($"移除来源失败：{ex.GetType().Name}");
            _bannerMessage = Strings.bookmarks_bookmarks_layout_099.CurrentValue;
            _bannerTone = BannerTone.Error;
        }
        finally
        {
            _pendingRemoveSourceId = null;
            _busy = false;
            RebuildData();
        }
    }

    private async Task SaveFormCoreAsync()
    {
        if (_disposed || _busy || _form is null)
        {
            return;
        }

        var form = _form;
        var validation = UrlPolicy.ValidateCustom(form.Title, form.Url, form.Alias, form.Folder, form.Pinned);
        if (!validation.IsValid || validation.Values is null)
        {
            form.Error = validation.FirstError ?? Strings.bookmarks_bookmarks_layout_098.CurrentValue;
            RebuildData();
            return;
        }

        if (!_store.IsAliasAvailable(form.Alias, form.Mode == BookmarkFormMode.Edit ? form.ItemId : null))
        {
            form.Error = Strings.bookmarks_bookmarks_layout_097.CurrentValue;
            RebuildData();
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _busy = true;
        RequestRender();
        var token = _layoutCts.Token;
        var input = new CustomBookmarkInput(form.Title, form.Url, form.Alias, form.Folder, form.Pinned);
        try
        {
            await Task.Run(
                () => form.Mode == BookmarkFormMode.Edit
                    ? _store.UpdateCustomAsync(form.ItemId!, input, token)
                    : _store.AddCustomAsync(input, token),
                token).ConfigureAwait(true);

            if (_disposed) return;

            _form = null;
            _bannerTone = BannerTone.Success;
            _bannerMessage = form.Mode == BookmarkFormMode.Edit ? Strings.bookmarks_bookmarks_layout_096.CurrentValue : Strings.bookmarks_bookmarks_layout_095.CurrentValue;
            _retryImport = null;
            if (_selectedFilter.StartsWith(SourcePrefix, StringComparison.Ordinal))
            {
                _selectedFilter = CustomFilter;
            }

            _pageLimit = PageSize;
        }
        catch (OperationCanceledException)
        {
            if (_disposed) return;

            form.Error = Strings.bookmarks_bookmarks_layout_094.CurrentValue;
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed) return;

            form.Error = ex.Kind == BookmarkErrorKind.AliasConflict ? Strings.bookmarks_bookmarks_layout_093.CurrentValue : ex.Message;
        }
        catch (Exception ex)
        {
            if (_disposed) return;

            _log.Warn($"保存快捷网址失败：{ex.GetType().Name}");
            form.Error = Strings.bookmarks_bookmarks_layout_092.CurrentValue;
        }
        finally
        {
            _busy = false;
            RebuildData();
        }
    }

    private async Task DeleteFormCoreAsync()
    {
        if (_disposed || _busy || _form is null || _form.Mode != BookmarkFormMode.Edit || _form.ItemId is null)
        {
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        var form = _form;
        var itemId = form.ItemId;
        _busy = true;
        RequestRender();
        var token = _layoutCts.Token;
        try
        {
            await Task.Run(() => _store.DeleteCustomAsync(itemId, token), token).ConfigureAwait(true);
            if (_disposed) return;

            _form = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_091.CurrentValue;
            _bannerTone = BannerTone.Success;
            _retryImport = null;
        }
        catch (OperationCanceledException)
        {
            if (_disposed) return;

            form.Error = Strings.bookmarks_bookmarks_layout_090.CurrentValue;
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed) return;

            form.ConfirmDelete = false;
            form.Error = ex.Message;
        }
        catch (Exception ex)
        {
            if (_disposed) return;

            _log.Warn($"删除快捷网址失败：{ex.GetType().Name}");
            form.Error = Strings.bookmarks_bookmarks_layout_089.CurrentValue;
        }
        finally
        {
            _busy = false;
            RebuildData();
        }
    }

    private async Task TogglePinAsync(string itemId, bool pinned)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _busy = true;
        RequestRender();
        var token = _layoutCts.Token;
        try
        {
            await Task.Run(() => _store.SetPinnedAsync(itemId, pinned, token), token).ConfigureAwait(true);
            if (_disposed) return;

            _bannerMessage = pinned ? Strings.bookmarks_bookmarks_layout_088.CurrentValue : Strings.bookmarks_bookmarks_layout_087.CurrentValue;
            _bannerTone = BannerTone.Success;
        }
        catch (OperationCanceledException)
        {
            // A canceled pin change leaves the previous banner in place.
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed) return;

            _bannerMessage = ex.Message;
            _bannerTone = BannerTone.Error;
        }
        catch (Exception ex)
        {
            if (_disposed) return;

            _log.Warn($"切换置顶失败：{ex.GetType().Name}");
            _bannerMessage = Strings.bookmarks_bookmarks_layout_086.CurrentValue;
            _bannerTone = BannerTone.Error;
        }
        finally
        {
            _busy = false;
            RebuildData();
        }
    }

    private async Task OpenSavedItemAsync(BookmarkItem item)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        var resultId = BookmarkSearch.BuildResultId(item);
        var token = _layoutCts.Token;
        try
        {
            var action = await Task.Run(
                () => BookmarkActivator.ActivateAsync(_store, resultId, token),
                token).ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            if (action is CommandAction.OpenUrl)
            {
                _context.Close(action);
            }
            else if (action is CommandAction.KeepOpen keepOpen)
            {
                _bannerMessage = keepOpen.Toast ?? Strings.bookmarks_bookmarks_layout_085.CurrentValue;
                _bannerTone = BannerTone.Warning;
                RebuildData();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                _log.Warn($"打开网址失败：{ex.GetType().Name}");
                _bannerMessage = Strings.bookmarks_bookmarks_layout_084.CurrentValue;
                _bannerTone = BannerTone.Error;
                RebuildData();
            }
        }
    }

    private void CopyItemUrl(BookmarkItem item)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        if (!UrlPolicy.TryValidateUrl(item.Url, out var parts, out _))
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_083.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildData();
            return;
        }

        _context.Close(new CommandAction.CopyText(parts.Url));
    }

    private void CopyFormUrl()
    {
        if (_disposed || _busy || _form is null)
        {
            return;
        }

        if (!UrlPolicy.TryValidateUrl(_form.Url, out var parts, out var error))
        {
            _form.Error = error;
            RebuildData();
            return;
        }

        _context.Close(new CommandAction.CopyText(parts.Url));
    }

    private async Task OpenFormUrlAsync()
    {
        if (_disposed || _busy || _form is null)
        {
            return;
        }

        if (!UrlPolicy.TryValidateUrl(_form.Url, out var parts, out var error))
        {
            _form.Error = error;
            RebuildData();
            return;
        }

        if (_form.Mode == BookmarkFormMode.Edit && _form.ItemId is not null)
        {
            var snapshot = _store.Current;
            if (snapshot.TryGetItem(_form.ItemId, out var existing) &&
                string.Equals(existing.Url, parts.Url, StringComparison.Ordinal))
            {
                await OpenSavedItemAsync(existing).ConfigureAwait(true);
                return;
            }
        }

        // 尚未保存或已改动表单网址：只校验后请求宿主打开，不改写库内条目，也不更新使用时间。
        _context.Close(new CommandAction.OpenUrl(parts.Url));
    }

    private bool EnsureStoreHealthyForUi()
    {
        if (_store.Health == BookmarkStoreHealth.Healthy)
        {
            return true;
        }

        _bannerMessage = _store.HealthDetail ?? Strings.bookmarks_bookmarks_layout_082.CurrentValue;
        _bannerTone = BannerTone.Error;
        RebuildData();
        return false;
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            var errorType = ex.GetType().Name;
            _log.Warn($"管理面板操作失败：{errorType}");
            if (!_disposed)
            {
                _busy = false;
                _importBusy = false;
                _bannerMessage = Strings.bookmarks_bookmarks_layout_081.CurrentValue;
                _bannerTone = BannerTone.Error;
                RebuildData();
            }
        }
    }

    private static string FormatLocalFullTime(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatLocalShortTime(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);

    private sealed class FormState
    {
        public BookmarkFormMode Mode { get; init; }

        public string? ItemId { get; init; }

        public string? SourceItemId { get; init; }

        public string Title { get; set; } = string.Empty;

        public string Url { get; set; } = string.Empty;

        public string Alias { get; set; } = string.Empty;

        public string Folder { get; set; } = string.Empty;

        public bool Pinned { get; set; }

        public bool ConfirmDelete { get; set; }

        public string? Error { get; set; }
    }

    private sealed record PreviewState(ImportPreview Preview, bool EmptyAcknowledged);

}
