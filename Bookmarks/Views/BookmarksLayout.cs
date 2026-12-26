using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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

internal sealed class BookmarkRowView
{
    public required BookmarkItem Item { get; init; }

    public string ItemId => Item.Id;

    public Button? EditButton { get; init; }

    public Button? PinButton { get; init; }

    public Button? CopyButton { get; init; }

    public Button? OpenButton { get; init; }

    public Button? SaveAsCopyButton { get; init; }

    public Border? Container { get; init; }
}

internal sealed class SourceFilterRow
{
    public required string Key { get; init; }

    public required string Title { get; init; }

    public required int Count { get; init; }

    public string? SnapshotSubtitle { get; init; }

    public Button? Button { get; init; }
}

/// <summary>
/// 网址管理面板：左列来源与条目数，右列网址列表、就地展开表单、导入确认与操作。
/// 搜索框作为实时筛选（标题、网址、别名或目录），兼容 760 DIP 宽与明暗主题。
/// </summary>
internal sealed partial class BookmarksLayout : UserControl, ILayout
{
    internal const int PageSize = 100;

    private const string AllFilter = "all";
    private const string CustomFilter = "custom";
    private const string SourcePrefix = "source:";
    private static string BookmarkPathHint =>
        Strings.bookmarks_bookmarks_layout_212.CurrentValue;

    private readonly ILayoutContext _context;
    private readonly BookmarkStore _store;
    private readonly IPluginLogger _log;
    private readonly BookmarksPalette _p;
    private readonly Border _root;
    private readonly CancellationTokenSource _layoutCts;
    private readonly List<Action> _dynamicSubscriptions = new();
    private readonly List<BookmarkRowView> _rowViews = new();
    private readonly List<SourceFilterRow> _sourceRows = new();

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

    private Button? _addButton;
    private Button? _pickFileButton;
    private Button? _emptyAddButton;
    private Button? _emptyPickButton;
    private Button? _leftAddSourceButton;
    private Button? _leftRefreshButton;
    private Button? _leftRemoveButton;
    private Button? _retryButton;
    private Button? _confirmRemoveSourceButton;
    private Button? _cancelRemoveSourceButton;
    private Button? _confirmImportButton;
    private Button? _cancelImportButton;
    private Button? _loadMoreButton;

    private TextBox? _formTitleBox;
    private TextBox? _formUrlBox;
    private TextBox? _formAliasBox;
    private TextBox? _formFolderBox;
    private CheckBox? _formPinnedBox;
    private TextBlock? _formErrorText;
    private Button? _formSaveButton;
    private Button? _formCancelButton;
    private Button? _formDeleteButton;
    private Button? _formConfirmDeleteButton;
    private Button? _formDeleteCancelButton;
    private Button? _formCopyButton;
    private Button? _formOpenButton;

    private TextBlock? _headerTitleText;
    private TextBlock? _headerSubtitleText;
    private TextBlock? _snapshotTimeText;
    private TextBlock? _bannerText;
    private TextBlock? _healthBannerText;
    private TextBlock? _previewSummaryText;
    private TextBlock? _previewTargetText;
    private TextBlock? _previewEmptyWarningText;
    private TextBlock? _emptyStateMessage;

    public BookmarksLayout(ILayoutContext context, BookmarkStore store, ManageCommand command)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(command);

        _context = context;
        _store = store;
        _log = context.Plugin.Log;
        _p = new BookmarksPalette();
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        InitializeComponent();
        _root = RootBorder;

        if (command.OpenAddForm)
        {
            _form = new FormState
            {
                Mode = BookmarkFormMode.Add,
                Url = command.UrlPrefill ?? string.Empty,
            };
            _focusFormOnRebuild = true;
        }

        RebuildUi(captureForm: false);
    }

    public Control Root => _root;

    public string? SearchBoxPlaceholder => Strings.bookmarks_bookmarks_layout_211.CurrentValue;

    internal Func<Task<string?>>? FilePickerOverride { get; set; }

    internal IReadOnlyList<BookmarkRowView> RowViews => _rowViews;

    internal IReadOnlyList<SourceFilterRow> SourceRows => _sourceRows;

    internal string SelectedFilterKey => _selectedFilter;

    internal string FilterText => _filterText;

    internal int FilteredItemCount => _filteredItemCount;

    internal int ShownRowCount => _rowViews.Count;

    internal bool IsBusy => _busy;

    internal bool IsImportBusy => _importBusy;

    internal string? BannerMessage => _bannerMessage;

    internal bool HasBanner => !string.IsNullOrEmpty(_bannerMessage);

    internal Button? AddButton => _addButton;

    internal Button? EmptyAddButton => _emptyAddButton;

    internal Button? EmptyPickButton => _emptyPickButton;

    internal Button? PickFileButton => _pickFileButton;

    internal Button? LeftAddSourceButton => _leftAddSourceButton;

    internal Button? LeftRefreshButton => _leftRefreshButton;

    internal Button? LeftRemoveButton => _leftRemoveButton;

    internal Button? RetryButton => _retryButton;

    internal Button? ConfirmRemoveSourceButton => _confirmRemoveSourceButton;

    internal Button? CancelRemoveSourceButton => _cancelRemoveSourceButton;

    internal Button? ConfirmImportButton => _confirmImportButton;

    internal Button? CancelImportButton => _cancelImportButton;

    internal TextBlock? HeaderTitleText => _headerTitleText;

    internal TextBlock? HeaderSubtitleText => _headerSubtitleText;

    internal TextBlock? SnapshotTimeText => _snapshotTimeText;

    internal TextBlock? BannerText => _bannerText;

    internal TextBlock? HealthBannerText => _healthBannerText;

    internal TextBlock? PreviewSummaryText => _previewSummaryText;

    internal TextBlock? PreviewTargetText => _previewTargetText;

    internal TextBlock? PreviewEmptyWarningText => _previewEmptyWarningText;

    internal TextBlock? EmptyStateMessage => _emptyStateMessage;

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

    internal string? FormItemTitle => _form?.Title;

    internal bool FormDeleteConfirming => _form?.ConfirmDelete ?? false;

    internal TextBox? FormTitleBox => _formTitleBox;

    internal TextBox? FormUrlBox => _formUrlBox;

    internal TextBox? FormAliasBox => _formAliasBox;

    internal TextBox? FormFolderBox => _formFolderBox;

    internal CheckBox? FormPinnedBox => _formPinnedBox;

    internal TextBlock? FormErrorText => _formErrorText;

    internal Button? FormSaveButton => _formSaveButton;

    internal Button? FormCancelButton => _formCancelButton;

    internal Button? FormDeleteButton => _formDeleteButton;

    internal Button? FormConfirmDeleteButton => _formConfirmDeleteButton;

    internal Button? FormDeleteCancelButton => _formDeleteCancelButton;

    internal Button? FormCopyButton => _formCopyButton;

    internal Button? FormOpenButton => _formOpenButton;

    internal Button? LoadMoreButton => _loadMoreButton;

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
        RebuildUi(captureForm: false);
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
        RebuildUi(captureForm: false);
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
        RebuildUi(captureForm: false);
    }

    internal void CancelForm()
    {
        if (_disposed || _busy || _form is null)
        {
            return;
        }

        _form = null;
        RebuildUi(captureForm: false);
    }

    internal void SelectFilter(string key)
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        _selectedFilter = key;
        _pageLimit = PageSize;
        RebuildUi(captureForm: true);
    }

    internal void LoadMore()
    {
        if (_disposed || _busy || _importBusy)
        {
            return;
        }

        _pageLimit += PageSize;
        RebuildUi(captureForm: true);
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
        RebuildUi(captureForm: true);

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
                RebuildUi(captureForm: true);
                return;
            }

            var preview = _store.PrepareImportPreview(result.Data);
            _preview = new PreviewState(preview, EmptyAcknowledged: false);
            _bannerMessage = null;
            _bannerTone = BannerTone.Info;
            _retryImport = null;
            RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
            return;
        }

        if (_preview is not null)
        {
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_204.CurrentValue;
            _bannerTone = BannerTone.Info;
            _retryImport = _lastImportRequest;
            RebuildUi(captureForm: true);
        }
    }

    internal async Task CommitImportForTestAsync(bool emptyConfirmed = true)
    {
        var preview = _preview;
        if (preview is null)
        {
            return;
        }

        await CommitPreviewAsync(preview, emptyConfirmed).ConfigureAwait(true);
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
            RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _pendingRemoveSourceId = source.Id;
        RebuildUi(captureForm: true);
    }

    internal async Task SaveFormForTestAsync() => await SaveFormCoreAsync().ConfigureAwait(true);

    internal async Task DeleteFormForTestAsync() => await DeleteFormCoreAsync().ConfigureAwait(true);

    internal async Task TogglePinForTestAsync(string itemId)
    {
        var snapshot = _store.Current;
        if (snapshot.TryGetItem(itemId, out var item))
        {
            await TogglePinAsync(itemId, !item.Pinned).ConfigureAwait(true);
        }
    }

    internal async Task OpenRowForTestAsync(string itemId)
    {
        var snapshot = _store.Current;
        if (snapshot.TryGetItem(itemId, out var item))
        {
            await OpenSavedItemAsync(item).ConfigureAwait(true);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _importVersion++;
        _busy = false;
        _importBusy = false;
        try
        {
            _layoutCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _importCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _importCts?.Dispose();
        _importCts = null;
        _layoutCts.Dispose();
        DetachDynamicHandlers();
        _rowViews.Clear();
        _sourceRows.Clear();
        ClearControlReferences();
        _form = null;
        _preview = null;
        _retryImport = null;
        _lastImportRequest = null;
        _pendingRemoveSourceId = null;
        _root.Child = null;
        _log.Debug("网址管理面板已释放。");
        return ValueTask.CompletedTask;
    }

    private void ApplyFilter(string? text)
    {
        _filterText = text?.Trim() ?? string.Empty;
        _pageLimit = PageSize;
        RebuildUi(captureForm: true);
    }

    private void RebuildUi(bool captureForm)
    {
        if (_disposed)
        {
            return;
        }

        if (captureForm && _form is not null && _formTitleBox is not null)
        {
            CaptureFormFromControls();
        }

        DetachDynamicHandlers();
        _rowViews.Clear();
        _sourceRows.Clear();
        ClearControlReferences();

        var snapshot = _store.Current;
        NormalizeSelectedFilter(snapshot);
        var filtered = BuildFilteredItems(snapshot);
        _filteredItemCount = filtered.Count;

        BuildLeftPanel(snapshot);
        BuildHeader(snapshot);
        BuildBanners(snapshot);
        BuildListContent(snapshot, filtered);

        if (_focusFormOnRebuild)
        {
            _focusFormOnRebuild = false;
            var box = _formTitleBox;
            _context.Dispatcher.Post(() =>
            {
                if (!_disposed)
                {
                    box?.Focus();
                }
            });
        }
    }

    private void OnHeaderAddClick(object? sender, RoutedEventArgs e) => BeginAddForm();

    private void OnHeaderPickClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(HandlePickFileAsync);

    private void OnLeftAddClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(HandlePickFileAsync);

    private void OnLeftRefreshClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(RefreshSelectedSourceAsync);

    private void OnLeftRemoveClick(object? sender, RoutedEventArgs e) => BeginRemoveSelectedSource();

    private void BuildLeftPanel(BookmarkSnapshot snapshot)
    {
        SourceStack.Children.Clear();
        SourceStack.Children.Add(BuildSourceRow(
            AllFilter,
            Strings.bookmarks_bookmarks_layout_201.CurrentValue,
            snapshot.Items.Count,
            snapshot.Sources.Count > 0
                ? string.Format(Strings.bookmarks_bookmarks_layout_200.CurrentValue, snapshot.Sources.Count)
                : Strings.bookmarks_bookmarks_layout_199.CurrentValue,
            selected: _selectedFilter == AllFilter));

        SourceStack.Children.Add(BuildSourceRow(
            CustomFilter,
            Strings.bookmarks_bookmarks_layout_198.CurrentValue,
            snapshot.CountItems(null),
            Strings.bookmarks_bookmarks_layout_197.CurrentValue,
            selected: _selectedFilter == CustomFilter));

        foreach (var source in snapshot.Sources)
        {
            var key = SourcePrefix + source.Id;
            SourceStack.Children.Add(BuildSourceRow(
                key,
                source.Browser + " · " + source.Profile,
                snapshot.CountItems(source.Id),
                Strings.bookmarks_bookmarks_layout_196.CurrentValue + FormatLocalShortTime(source.RefreshedUtc),
                selected: string.Equals(_selectedFilter, key, StringComparison.Ordinal),
                tooltip: source.Path));
        }

        var selectedSource = GetSelectedImportedSource();
        var canModifySource = selectedSource is not null && !_busy && !_importBusy;
        _leftAddSourceButton = LeftAddSourceButtonView;
        _leftRefreshButton = LeftRefreshButtonView;
        _leftRemoveButton = LeftRemoveButtonView;
        _leftAddSourceButton.IsEnabled = !_busy && !_importBusy;
        _leftRefreshButton.IsEnabled = canModifySource;
        _leftRemoveButton.IsEnabled = canModifySource;
    }

    private Control BuildSourceRow(string key, string title, int count, string? subtitle, bool selected, string? tooltip = null)
    {
        var row = new BookmarkSourceRowControl(
            title,
            count,
            subtitle,
            selected,
            _p.PrimaryText,
            _p.AccentSoft,
            _p.TertiaryText,
            tooltip);
        row.Clicked += (_, _) => SelectFilter(key);
        _sourceRows.Add(new SourceFilterRow
        {
            Key = key,
            Title = title,
            Count = count,
            SnapshotSubtitle = subtitle,
            Button = row.Button,
        });
        return row;
    }

    private void BuildHeader(BookmarkSnapshot snapshot)
    {
        var selectedSource = GetSelectedImportedSource();
        string title;
        string subtitle;
        string snapshotTime;

        if (string.Equals(_selectedFilter, CustomFilter, StringComparison.Ordinal))
        {
            title = Strings.bookmarks_bookmarks_layout_189.CurrentValue;
            subtitle = string.Format(Strings.bookmarks_bookmarks_layout_188.CurrentValue, snapshot.CountItems(null));
            snapshotTime = Strings.bookmarks_bookmarks_layout_187.CurrentValue;
        }
        else if (selectedSource is not null)
        {
            title = selectedSource.Browser + " · " + selectedSource.Profile;
            subtitle = string.Format(Strings.bookmarks_bookmarks_layout_186.CurrentValue, snapshot.CountItems(selectedSource.Id));
            snapshotTime = Strings.bookmarks_bookmarks_layout_185.CurrentValue + FormatLocalFullTime(selectedSource.RefreshedUtc);
        }
        else
        {
            title = Strings.bookmarks_bookmarks_layout_184.CurrentValue;
            subtitle = string.Format(
                Strings.bookmarks_bookmarks_layout_183.CurrentValue,
                snapshot.Items.Count,
                snapshot.CountItems(null),
                snapshot.Items.Count - snapshot.CountItems(null));
            snapshotTime = snapshot.Sources.Count == 0
                ? Strings.bookmarks_bookmarks_layout_182.CurrentValue
                : Strings.bookmarks_bookmarks_layout_181.CurrentValue + FormatLocalFullTime(snapshot.Sources.Max(s => s.RefreshedUtc));
        }

        if (_filterText.Length > 0)
        {
            subtitle += string.Format(Strings.bookmarks_bookmarks_layout_180.CurrentValue, _filteredItemCount);
        }

        _headerTitleText = HeaderTitleView;
        _headerSubtitleText = HeaderSubtitleView;
        _snapshotTimeText = SnapshotTimeView;
        _headerTitleText.Text = title;
        _headerSubtitleText.Text = subtitle;
        _snapshotTimeText.Text = snapshotTime;
        _addButton = AddButtonView;
        _pickFileButton = PickFileButtonView;
        _addButton.IsEnabled = !_busy && !_importBusy;
        _pickFileButton.IsEnabled = !_busy && !_importBusy;
    }

    private void BuildBanners(BookmarkSnapshot snapshot)
    {
        var p = _p;
        BannersHost.Children.Clear();

        if (_store.Health != BookmarkStoreHealth.Healthy)
        {
            var detail = _store.HealthDetail ?? Strings.bookmarks_bookmarks_layout_177.CurrentValue;
            var health = new BookmarkBannerControl(p.Warning, p.Well, p.Error, detail);
            _healthBannerText = health.MessageTextControl;
            BannersHost.Children.Add(health);
        }

        if (_pendingRemoveSourceId is not null)
        {
            var source = snapshot.FindSource(_pendingRemoveSourceId);
            if (source is not null)
            {
                var remove = new BookmarkBannerControl(
                    p.Warning,
                    p.Well,
                    p.PrimaryText,
                    string.Format(
                        Strings.bookmarks_bookmarks_layout_176.CurrentValue,
                        source.Browser,
                        source.Profile,
                        snapshot.CountItems(source.Id)),
                    primaryText: Strings.bookmarks_bookmarks_layout_175.CurrentValue,
                    secondaryText: Strings.bookmarks_bookmarks_layout_174.CurrentValue);
                _confirmRemoveSourceButton = remove.PrimaryButton;
                _cancelRemoveSourceButton = remove.SecondaryButton;
                _confirmRemoveSourceButton.IsEnabled = !_busy && !_importBusy;
                _cancelRemoveSourceButton.IsEnabled = !_busy && !_importBusy;
                Attach(_confirmRemoveSourceButton, () => _ = RunSafeAsync(ConfirmRemoveSourceAsync));
                Attach(_cancelRemoveSourceButton, () =>
                {
                    _pendingRemoveSourceId = null;
                    RebuildUi(captureForm: true);
                });
                BannersHost.Children.Add(remove);
            }
        }

        if (_importBusy)
        {
            var busy = new BookmarkBannerControl(
                p.Accent,
                p.Well,
                p.SecondaryText,
                Strings.bookmarks_bookmarks_layout_173.CurrentValue,
                secondaryText: Strings.bookmarks_bookmarks_layout_172.CurrentValue);
            _cancelImportButton = busy.SecondaryButton;
            Attach(_cancelImportButton, CancelImport);
            BannersHost.Children.Add(busy);
        }
        else if (_preview is not null)
        {
            BannersHost.Children.Add(BuildPreviewPanel(_preview));
        }

        if (!string.IsNullOrEmpty(_bannerMessage))
        {
            var banner = new BookmarkBannerControl(
                ToneBorder(_bannerTone),
                p.Well,
                ToneBrush(_bannerTone),
                _bannerMessage,
                primaryText: _retryImport is not null ? Strings.bookmarks_bookmarks_layout_171.CurrentValue : null);
            _bannerText = banner.MessageTextControl;
            if (_retryImport is not null)
            {
                _retryButton = banner.PrimaryButton;
                _retryButton.IsEnabled = !_busy && !_importBusy;
                Attach(_retryButton, () => _ = RunSafeAsync(RetryImportAsync));
            }
            BannersHost.Children.Add(banner);
        }
    }

    private Control BuildPreviewPanel(PreviewState state)
    {
        var p = _p;
        var preview = state.Preview;
        var summary = string.Format(Strings.bookmarks_bookmarks_layout_170.CurrentValue, preview.ValidCount, preview.SkippedCount);
        var target = preview.IsReplacement
            ? string.Format(Strings.bookmarks_bookmarks_layout_169.CurrentValue, preview.ReplacingLabel)
            : string.Format(Strings.bookmarks_bookmarks_layout_168.CurrentValue, preview.TargetLabel);
        string? warning = null;
        if (preview.IsEmpty)
        {
            warning = state.EmptyAcknowledged
                ? Strings.bookmarks_bookmarks_layout_167.CurrentValue
                : Strings.bookmarks_bookmarks_layout_166.CurrentValue;
        }

        var confirmText = preview.IsEmpty
            ? state.EmptyAcknowledged ? Strings.bookmarks_bookmarks_layout_165.CurrentValue : Strings.bookmarks_bookmarks_layout_164.CurrentValue
            : Strings.bookmarks_bookmarks_layout_163.CurrentValue;
        var panel = new BookmarkBannerControl(
            p.Accent,
            p.AccentSoft,
            p.PrimaryText,
            summary,
            primaryText: confirmText,
            secondaryText: Strings.bookmarks_bookmarks_layout_162.CurrentValue,
            detail: target,
            warning: warning,
            warningBrush: p.Warning);
        panel.MessageTextControl.FontWeight = FontWeight.SemiBold;
        _previewSummaryText = panel.MessageTextControl;
        _previewTargetText = panel.DetailTextControl;
        _previewEmptyWarningText = warning is not null ? panel.WarningTextControl : null;
        _confirmImportButton = panel.PrimaryButton;
        _cancelImportButton = panel.SecondaryButton;
        _confirmImportButton.IsEnabled = !_busy;
        _cancelImportButton.IsEnabled = !_busy;
        Attach(_confirmImportButton, () => _ = RunSafeAsync(ConfirmImportClickAsync));
        Attach(_cancelImportButton, CancelImport);
        return panel;
    }

    private void BuildListContent(BookmarkSnapshot snapshot, List<BookmarkItem> filtered)
    {
        ListStack.Children.Clear();
        var formBuilt = false;

        if (_form is not null && _form.Mode == BookmarkFormMode.Add)
        {
            ListStack.Children.Add(BuildFormPanel());
            formBuilt = true;
        }

        var countToShow = Math.Min(_pageLimit, filtered.Count);
        for (var i = 0; i < countToShow; i++)
        {
            var item = filtered[i];
            if (_form is not null &&
                _form.Mode != BookmarkFormMode.Add &&
                string.Equals(_form.ItemId, item.Id, StringComparison.Ordinal))
            {
                ListStack.Children.Add(BuildFormPanel());
                formBuilt = true;
                continue;
            }

            ListStack.Children.Add(BuildItemRow(item, snapshot));
        }

        if (_form is not null && !formBuilt)
        {
            // 正在编辑的条目被筛选隐藏时，仍将表单显示在列表顶部，避免输入丢失。
            ListStack.Children.Insert(0, BuildFormPanel());
            formBuilt = true;
        }

        if (filtered.Count > countToShow)
        {
            var more = new BookmarkLoadMoreControl(
                string.Format(Strings.bookmarks_bookmarks_layout_160.CurrentValue, countToShow, filtered.Count),
                Strings.bookmarks_bookmarks_layout_161.CurrentValue,
                !_busy && !_importBusy);
            _loadMoreButton = more.MoreButton;
            Attach(_loadMoreButton, LoadMore);
            ListStack.Children.Add(more);
        }

        if (filtered.Count == 0 && _form is null)
        {
            ListStack.Children.Add(BuildEmptyState(snapshot));
        }
    }

    private Control BuildEmptyState(BookmarkSnapshot snapshot)
    {
        var noItemsAtAll = snapshot.Items.Count == 0 && _filterText.Length == 0;
        var title = noItemsAtAll
            ? Strings.bookmarks_bookmarks_layout_155.CurrentValue
            : Strings.bookmarks_bookmarks_layout_154.CurrentValue;
        var message = noItemsAtAll
            ? Strings.bookmarks_bookmarks_layout_159.CurrentValue
            : Strings.bookmarks_bookmarks_layout_158.CurrentValue;
        var empty = new BookmarkEmptyStateControl(title, message, BookmarkPathHint);
        _emptyStateMessage = empty.MessageTextControl;
        _emptyAddButton = empty.AddButton;
        _emptyPickButton = empty.PickButton;
        _emptyAddButton.IsEnabled = !_busy && !_importBusy;
        _emptyPickButton.IsEnabled = !_busy && !_importBusy;
        Attach(_emptyAddButton, () => BeginAddForm());
        Attach(_emptyPickButton, () => _ = RunSafeAsync(HandlePickFileAsync));
        return empty;
    }

    private Control BuildItemRow(BookmarkItem item, BookmarkSnapshot snapshot)
    {
        var source = item.IsCustom ? null : snapshot.FindSource(item.SourceId);
        var sourceLabel = item.IsCustom
            ? Strings.bookmarks_bookmarks_layout_153.CurrentValue
            : source is null ? Strings.bookmarks_bookmarks_layout_152.CurrentValue : source.Browser + " · " + source.Profile;
        var enabled = !_busy && !_importBusy;
        var row = new BookmarkItemRowControl(item, sourceLabel, enabled);
        if (item.IsCustom)
        {
            Attach(row.EditButton, () => BeginEditForm(item.Id));
            Attach(row.PinButton, () => _ = RunSafeAsync(() => TogglePinAsync(item.Id, !item.Pinned)));
        }
        else
        {
            Attach(row.SaveAsCopyButton, () => BeginCopyForm(item.Id));
        }
        Attach(row.CopyButton, () => CopyItemUrl(item));
        Attach(row.OpenButton, () => _ = RunSafeAsync(() => OpenSavedItemAsync(item)));

        _rowViews.Add(new BookmarkRowView
        {
            Item = item,
            EditButton = item.IsCustom ? row.EditButton : null,
            PinButton = item.IsCustom ? row.PinButton : null,
            CopyButton = row.CopyButton,
            OpenButton = row.OpenButton,
            SaveAsCopyButton = item.IsCustom ? null : row.SaveAsCopyButton,
            Container = row.Container,
        });
        return row;
    }

    private Control BuildFormPanel()
    {
        var form = _form!;
        var isEdit = form.Mode == BookmarkFormMode.Edit;
        var heading = form.Mode switch
        {
            BookmarkFormMode.Add => Strings.bookmarks_bookmarks_layout_137.CurrentValue,
            BookmarkFormMode.Edit => Strings.bookmarks_bookmarks_layout_136.CurrentValue,
            _ => Strings.bookmarks_bookmarks_layout_135.CurrentValue,
        };
        var hint = form.Mode switch
        {
            BookmarkFormMode.Add => Strings.bookmarks_bookmarks_layout_134.CurrentValue,
            BookmarkFormMode.Edit => Strings.bookmarks_bookmarks_layout_133.CurrentValue,
            _ => Strings.bookmarks_bookmarks_layout_132.CurrentValue,
        };
        var panel = new BookmarkFormPanelControl(
            form.Mode,
            heading,
            hint,
            form.Title,
            form.Url,
            form.Alias,
            form.Folder,
            form.Pinned,
            form.Error,
            _busy,
            form.ConfirmDelete,
            _p.Accent,
            _p.WellBorder);

        _formTitleBox = panel.TitleBox;
        _formUrlBox = panel.UrlBox;
        _formAliasBox = panel.AliasBox;
        _formFolderBox = panel.FolderBox;
        _formPinnedBox = panel.PinnedCheck;
        _formErrorText = panel.ErrorText;
        if (form.ConfirmDelete && isEdit)
        {
            _formConfirmDeleteButton = panel.ConfirmDeleteButton;
            _formDeleteCancelButton = panel.DeleteCancelButton;
            Attach(_formConfirmDeleteButton, () => _ = RunSafeAsync(DeleteFormCoreAsync));
            Attach(_formDeleteCancelButton, () =>
            {
                if (_form is null)
                {
                    return;
                }

                _form.ConfirmDelete = false;
                _form.Error = null;
                RebuildUi(captureForm: true);
            });
        }
        else
        {
            _formSaveButton = panel.SaveButton;
            _formCancelButton = panel.CancelButton;
            Attach(_formSaveButton, () => _ = RunSafeAsync(SaveFormCoreAsync));
            Attach(_formCancelButton, CancelForm);
            if (isEdit)
            {
                _formDeleteButton = panel.DeleteButton;
                Attach(_formDeleteButton, () =>
                {
                    if (_form is null)
                    {
                        return;
                    }

                    _form.ConfirmDelete = true;
                    _form.Error = null;
                    RebuildUi(captureForm: true);
                });
            }

            _formCopyButton = panel.CopyButton;
            _formOpenButton = panel.OpenButton;
            Attach(_formCopyButton, CopyFormUrl);
            Attach(_formOpenButton, () => _ = RunSafeAsync(OpenFormUrlAsync));
        }

        return panel;
    }

    private void Attach(Button button, Action onClick)
    {
        EventHandler<RoutedEventArgs> handler = (_, _) =>
        {
            if (!_disposed)
            {
                onClick();
            }
        };
        button.Click += handler;
        _dynamicSubscriptions.Add(() => button.Click -= handler);
    }

    private void DetachDynamicHandlers()
    {
        for (var i = _dynamicSubscriptions.Count - 1; i >= 0; i--)
        {
            _dynamicSubscriptions[i]();
        }

        _dynamicSubscriptions.Clear();
    }

    private void ClearControlReferences()
    {
        _addButton = null;
        _pickFileButton = null;
        _emptyAddButton = null;
        _emptyPickButton = null;
        _leftAddSourceButton = null;
        _leftRefreshButton = null;
        _leftRemoveButton = null;
        _retryButton = null;
        _confirmRemoveSourceButton = null;
        _cancelRemoveSourceButton = null;
        _confirmImportButton = null;
        _cancelImportButton = null;
        _loadMoreButton = null;
        ClearFormControlReferences();
        _headerTitleText = null;
        _headerSubtitleText = null;
        _snapshotTimeText = null;
        _bannerText = null;
        _healthBannerText = null;
        _previewSummaryText = null;
        _previewTargetText = null;
        _previewEmptyWarningText = null;
        _emptyStateMessage = null;
    }

    private void ClearFormControlReferences()
    {
        _formTitleBox = null;
        _formUrlBox = null;
        _formAliasBox = null;
        _formFolderBox = null;
        _formPinnedBox = null;
        _formErrorText = null;
        _formSaveButton = null;
        _formCancelButton = null;
        _formDeleteButton = null;
        _formConfirmDeleteButton = null;
        _formDeleteCancelButton = null;
        _formCopyButton = null;
        _formOpenButton = null;
    }

    private void CaptureFormFromControls()
    {
        if (_form is null || _formTitleBox is null)
        {
            return;
        }

        _form.Title = _formTitleBox.Text ?? string.Empty;
        _form.Url = _formUrlBox?.Text ?? string.Empty;
        _form.Alias = _formAliasBox?.Text ?? string.Empty;
        _form.Folder = _formFolderBox?.Text ?? string.Empty;
        _form.Pinned = _formPinnedBox?.IsChecked == true;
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
                RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
            return;
        }

        await StartImportFromPathAsync(path, refreshSourceId: null).ConfigureAwait(true);
    }

    private async Task<string?> PickBookmarkFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(_root);
        if (topLevel?.StorageProvider is null || !topLevel.StorageProvider.CanOpen)
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_113.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildUi(captureForm: true);
            return null;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.bookmarks_bookmarks_layout_112.CurrentValue,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Strings.bookmarks_bookmarks_layout_111.CurrentValue) { Patterns = ["Bookmarks", "*.json"] },
                new FilePickerFileType(Strings.bookmarks_bookmarks_layout_110.CurrentValue) { Patterns = ["*"] },
            ],
        }).ConfigureAwait(true);

        if (files.Count == 0)
        {
            return null;
        }

        var local = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(local))
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_109.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _busy = true;
        _preview = state;
        _bannerMessage = null;
        RebuildUi(captureForm: true);
        var token = _layoutCts.Token;
        try
        {
            var result = await Task.Run(
                () => _store.CommitImportAsync(state.Preview.Data, emptyConfirmed, token),
                token).ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            _busy = false;
            _preview = null;
            _retryImport = null;
            _lastImportRequest = null;
            _selectedFilter = SourcePrefix + result.Source.Id;
            _pageLimit = PageSize;
            var prefix = result.Replaced ? Strings.bookmarks_bookmarks_layout_106.CurrentValue : Strings.bookmarks_bookmarks_layout_105.CurrentValue;
            _bannerMessage = string.Format(Strings.bookmarks_bookmarks_layout_104.CurrentValue, prefix, result.ValidCount, result.SkippedCount);
            _bannerTone = BannerTone.Success;
            RebuildUi(captureForm: true);
        }
        catch (OperationCanceledException)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_103.CurrentValue;
            _bannerTone = BannerTone.Info;
            _retryImport = _lastImportRequest;
            RebuildUi(captureForm: true);
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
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
            else
            {
                _preview = state with { EmptyAcknowledged = state.EmptyAcknowledged };
            }

            RebuildUi(captureForm: true);
        }
        catch (Exception ex)
        {
            if (_disposed)
            {
                return;
            }

            _log.Warn($"保存导入快照失败：{ex.GetType().Name}");
            _busy = false;
            _preview = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_102.CurrentValue;
            _bannerTone = BannerTone.Error;
            _retryImport = _lastImportRequest;
            RebuildUi(captureForm: true);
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
            RebuildUi(captureForm: true);
            return;
        }

        var sourceId = _pendingRemoveSourceId;
        _busy = true;
        RebuildUi(captureForm: true);
        var token = _layoutCts.Token;
        try
        {
            var result = await Task.Run(() => _store.RemoveSourceAsync(sourceId, token), token).ConfigureAwait(true);
            if (_disposed)
            {
                return;
            }

            _busy = false;
            _pendingRemoveSourceId = null;
            if (string.Equals(_selectedFilter, SourcePrefix + sourceId, StringComparison.Ordinal))
            {
                _selectedFilter = AllFilter;
            }

            _bannerMessage = string.Format(Strings.bookmarks_bookmarks_layout_101.CurrentValue, result.RemovedItems);
            _bannerTone = BannerTone.Success;
            _retryImport = null;
            RebuildUi(captureForm: true);
        }
        catch (OperationCanceledException)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            _pendingRemoveSourceId = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_100.CurrentValue;
            _bannerTone = BannerTone.Info;
            RebuildUi(captureForm: true);
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            _pendingRemoveSourceId = null;
            _bannerMessage = ex.Message;
            _bannerTone = BannerTone.Error;
            RebuildUi(captureForm: true);
        }
        catch (Exception ex)
        {
            if (_disposed)
            {
                return;
            }

            _log.Warn($"移除来源失败：{ex.GetType().Name}");
            _busy = false;
            _pendingRemoveSourceId = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_099.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildUi(captureForm: true);
        }
    }

    private async Task SaveFormCoreAsync()
    {
        if (_disposed || _busy || _form is null)
        {
            return;
        }

        CaptureFormFromControls();
        var form = _form;
        var validation = UrlPolicy.ValidateCustom(form.Title, form.Url, form.Alias, form.Folder, form.Pinned);
        if (!validation.IsValid || validation.Values is null)
        {
            form.Error = validation.FirstError ?? Strings.bookmarks_bookmarks_layout_098.CurrentValue;
            RebuildUi(captureForm: false);
            return;
        }

        if (!_store.IsAliasAvailable(form.Alias, form.Mode == BookmarkFormMode.Edit ? form.ItemId : null))
        {
            form.Error = Strings.bookmarks_bookmarks_layout_097.CurrentValue;
            RebuildUi(captureForm: false);
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _busy = true;
        var token = _layoutCts.Token;
        var input = new CustomBookmarkInput(form.Title, form.Url, form.Alias, form.Folder, form.Pinned);
        try
        {
            var item = await Task.Run(
                () => form.Mode == BookmarkFormMode.Edit
                    ? _store.UpdateCustomAsync(form.ItemId!, input, token)
                    : _store.AddCustomAsync(input, token),
                token).ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            _busy = false;
            _form = null;
            _bannerTone = BannerTone.Success;
            _bannerMessage = form.Mode == BookmarkFormMode.Edit ? Strings.bookmarks_bookmarks_layout_096.CurrentValue : Strings.bookmarks_bookmarks_layout_095.CurrentValue;
            _retryImport = null;
            if (_selectedFilter.StartsWith(SourcePrefix, StringComparison.Ordinal))
            {
                _selectedFilter = CustomFilter;
            }

            _pageLimit = PageSize;
            RebuildUi(captureForm: false);
        }
        catch (OperationCanceledException)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            form.Error = Strings.bookmarks_bookmarks_layout_094.CurrentValue;
            RebuildUi(captureForm: false);
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            form.Error = ex.Kind == BookmarkErrorKind.AliasConflict ? Strings.bookmarks_bookmarks_layout_093.CurrentValue : ex.Message;
            RebuildUi(captureForm: false);
        }
        catch (Exception ex)
        {
            if (_disposed)
            {
                return;
            }

            _log.Warn($"保存快捷网址失败：{ex.GetType().Name}");
            _busy = false;
            form.Error = Strings.bookmarks_bookmarks_layout_092.CurrentValue;
            RebuildUi(captureForm: false);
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

        var itemId = _form.ItemId;
        _busy = true;
        var token = _layoutCts.Token;
        try
        {
            await Task.Run(() => _store.DeleteCustomAsync(itemId, token), token).ConfigureAwait(true);
            if (_disposed)
            {
                return;
            }

            _busy = false;
            _form = null;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_091.CurrentValue;
            _bannerTone = BannerTone.Success;
            _retryImport = null;
            RebuildUi(captureForm: false);
        }
        catch (OperationCanceledException)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            if (_form is not null)
            {
                _form.Error = Strings.bookmarks_bookmarks_layout_090.CurrentValue;
            }

            RebuildUi(captureForm: false);
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            if (_form is not null)
            {
                _form.ConfirmDelete = false;
                _form.Error = ex.Message;
            }

            RebuildUi(captureForm: false);
        }
        catch (Exception ex)
        {
            if (_disposed)
            {
                return;
            }

            _log.Warn($"删除快捷网址失败：{ex.GetType().Name}");
            _busy = false;
            if (_form is not null)
            {
                _form.Error = Strings.bookmarks_bookmarks_layout_089.CurrentValue;
            }

            RebuildUi(captureForm: false);
        }
    }

    private async Task TogglePinAsync(string itemId, bool pinned)
    {
        if (_disposed || _busy)
        {
            return;
        }

        if (!EnsureStoreHealthyForUi())
        {
            return;
        }

        _busy = true;
        var token = _layoutCts.Token;
        try
        {
            await Task.Run(() => _store.SetPinnedAsync(itemId, pinned, token), token).ConfigureAwait(true);
            if (_disposed)
            {
                return;
            }

            _busy = false;
            _bannerMessage = pinned ? Strings.bookmarks_bookmarks_layout_088.CurrentValue : Strings.bookmarks_bookmarks_layout_087.CurrentValue;
            _bannerTone = BannerTone.Success;
            RebuildUi(captureForm: true);
        }
        catch (OperationCanceledException)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            RebuildUi(captureForm: true);
        }
        catch (BookmarkStoreException ex)
        {
            if (_disposed)
            {
                return;
            }

            _busy = false;
            _bannerMessage = ex.Message;
            _bannerTone = BannerTone.Error;
            RebuildUi(captureForm: true);
        }
        catch (Exception ex)
        {
            if (_disposed)
            {
                return;
            }

            _log.Warn($"切换置顶失败：{ex.GetType().Name}");
            _busy = false;
            _bannerMessage = Strings.bookmarks_bookmarks_layout_086.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildUi(captureForm: true);
        }
    }

    private async Task OpenSavedItemAsync(BookmarkItem item)
    {
        if (_disposed || _busy)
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
                RebuildUi(captureForm: true);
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
                RebuildUi(captureForm: true);
            }
        }
    }

    private void CopyItemUrl(BookmarkItem item)
    {
        if (_disposed || _busy)
        {
            return;
        }

        if (!UrlPolicy.TryValidateUrl(item.Url, out var parts, out _))
        {
            _bannerMessage = Strings.bookmarks_bookmarks_layout_083.CurrentValue;
            _bannerTone = BannerTone.Error;
            RebuildUi(captureForm: true);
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

        CaptureFormFromControls();
        if (!UrlPolicy.TryValidateUrl(_form.Url, out var parts, out var error))
        {
            _form.Error = error;
            RebuildUi(captureForm: false);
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

        CaptureFormFromControls();
        if (!UrlPolicy.TryValidateUrl(_form.Url, out var parts, out var error))
        {
            _form.Error = error;
            RebuildUi(captureForm: false);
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
        RebuildUi(captureForm: true);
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
                RebuildUi(captureForm: true);
            }
        }
    }

    private IBrush ToneBrush(BannerTone tone) => tone switch
    {
        BannerTone.Success => _p.Success,
        BannerTone.Warning => _p.Warning,
        BannerTone.Error => _p.Error,
        _ => _p.AccentText,
    };

    private IBrush ToneBorder(BannerTone tone) => tone switch
    {
        BannerTone.Success => _p.Success,
        BannerTone.Warning => _p.Warning,
        BannerTone.Error => _p.Error,
        _ => _p.Accent,
    };

    private static string FormatLocalFullTime(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatLocalShortTime(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);

    private enum BannerTone
    {
        Info,
        Success,
        Warning,
        Error,
    }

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
