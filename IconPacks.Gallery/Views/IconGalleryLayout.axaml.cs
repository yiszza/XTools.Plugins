using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IconPacks.Tags;
using IconPacks.Gallery.Localization;
using IconPacks.Gallery.Services;
using XTools.Contracts;

namespace IconPacks.Gallery.Views;

internal enum IconGalleryMode
{
    All,
    Favorites,
    Recent,
}

/// <summary>
/// IconPacks.Gallery 面板：内部搜索框调用 IconPacks.Tags（防抖），支持名称/标签范围、图标库、样式、
/// 全部/收藏/最近分段切换，直接绑定 PathData 绘制网格；右侧预览详情与 SVG / Path 两种导出。
/// </summary>
internal sealed partial class IconGalleryLayout : UserControl, ILayout
{
    internal const double PreviewSize = 72;

    private static readonly string[] PaletteHexes =
        { "#0067C0", "#1F1F1F", "#FFFFFF", "#D13438", "#107C10", "#8764B8", "#CA5010" };

    private static readonly string[] TextBoxTransparentKeys =
    {
        "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
        "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
    };

    private static readonly IBrush GoldStar = new SolidColorBrush(Color.Parse("#F0A020"));
    private static readonly IBrush MutedStar = new SolidColorBrush(Color.Parse("#909090"));

    private readonly ILayoutContext _context;
    private readonly IPluginContext _pluginContext;
    private readonly IconCatalogService _catalog;
    private readonly CancellationTokenSource _layoutCts;
    private readonly DispatcherTimer _statusTimer;
    private readonly List<ColorSwatchItem> _swatches;

    private string _query;
    private string? _selectedPack;
    private string? _selectedVariant;
    private IconSearchField _searchField = IconSearchField.All;
    private IconGalleryMode _mode = IconGalleryMode.All;
    private IconExportFormat _exportFormat = IconExportFormat.Path;

    private List<IconEntry> _filteredIcons = new();
    private List<IconCardItem> _pageItems = new();
    private IconCardItem? _selectedItem;
    private ColorSwatchItem _selectedSwatch = null!;
    private int _pageIndex;
    private int _columns = 6;

    private CancellationTokenSource? _searchDebounceCts;
    private Task _pendingSearchTask = Task.CompletedTask;
    private bool _suppressFilterEvents;
    private bool _disposed;

    public IconGalleryLayout(
        ILayoutContext context,
        IPluginContext pluginContext,
        IconCatalogService catalog,
        string initialQuery)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _pluginContext = pluginContext ?? throw new ArgumentNullException(nameof(pluginContext));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        InitializeComponent();

        foreach (var key in TextBoxTransparentKeys)
        {
            SearchInputBox.Resources[key] = Brushes.Transparent;
        }

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread)
        {
            Interval = TimeSpan.FromSeconds(1.8),
        };
        _statusTimer.Tick += OnStatusTimerTick;

        _query = initialQuery?.Trim() ?? string.Empty;
        _exportFormat = _catalog.DefaultFormat;
        _suppressFilterEvents = true;
        try
        {
            PackBox.ItemsSource = BuildPackFilterOptions();
            PackBox.SelectedIndex = 0;
            ReloadVariantOptions(null, null);
            FieldBox.ItemsSource = new FilterOption[]
            {
                new FilterOption(Strings.field_all.CurrentValue, "all"),
                new FilterOption(Strings.field_name.CurrentValue, "name"),
                new FilterOption(Strings.field_tag.CurrentValue, "tag"),
            };
            FieldBox.SelectedIndex = 0;

            PageSizeBox.ItemsSource = IconCatalogService.SupportedPageSizes
                .Select(size => new FilterOption(size.ToString(CultureInfo.InvariantCulture), size.ToString(CultureInfo.InvariantCulture)))
                .ToArray();
            var pageSizeIndex = Array.IndexOf(IconCatalogService.SupportedPageSizes, _catalog.PageSize);
            PageSizeBox.SelectedIndex = pageSizeIndex >= 0 ? pageSizeIndex : 0;

            _swatches = PaletteHexes.Select(hex => new ColorSwatchItem(hex)).ToList();
            _selectedSwatch = _swatches.FirstOrDefault(s => string.Equals(s.Hex, _catalog.PreviewColorHex, StringComparison.OrdinalIgnoreCase))
                ?? new ColorSwatchItem(_catalog.PreviewColorHex);
            if (!_swatches.Contains(_selectedSwatch))
            {
                _swatches.Insert(0, _selectedSwatch);
            }

            _selectedSwatch.IsSelected = true;
            ColorSwatchItems.ItemsSource = _swatches;
            SearchInputBox.Text = _query;
        }
        finally
        {
            _suppressFilterEvents = false;
        }

        ApplyFormatSelection(_exportFormat, persist: false);
        ApplyModeSelection(IconGalleryMode.All, search: false);
        UpdateClearButtonVisibility();
        GridScroll.SizeChanged += (_, _) => UpdateGridColumns();
        DataPreviewBox.SizeChanged += (_, _) => UpdateDataPreviewText();
        IconItems.LayoutUpdated += OnIconItemsLayoutUpdated;
        RootBorder.AddHandler(InputElement.KeyDownEvent, OnRootKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);

        RunSearch(resetPage: true);

        AttachedToVisualTree += OnRootAttachedToVisualTree;
    }

    public Control Root => this;

    public string? SearchBoxPlaceholder => null;

    public void OnSearchTextChanged(string text)
    {
        if (_disposed)
        {
            return;
        }

        _query = (text ?? string.Empty).Trim();
        SearchInputBox.Text = _query;
        UpdateClearButtonVisibility();
        RunSearch(resetPage: true);
    }

    internal TextBox SearchBox => SearchInputBox;
    internal ComboBox PackFilterBox => PackBox;
    internal ComboBox VariantFilterBox => VariantBox;
    internal ComboBox FieldFilterBox => FieldBox;
    internal Button FormatSvgToggle => FormatSvgButton;
    internal Button FormatPathToggle => FormatPathButton;
    internal bool FormatSvgActive => FormatSvgButton.Classes.Contains("active");
    internal bool FormatPathActive => FormatPathButton.Classes.Contains("active");
    
    internal Button CopyButtonControl => CopyDataButton;
    internal TextBlock DataPreviewControl => DataPreviewText;
    internal Avalonia.Controls.Shapes.Path PreviewPathControl => PreviewPath;
    internal Border PreviewStageControl => PreviewStageBorder;
    internal Border PackBadgeControl => DetailPackBadge;
    internal Border VariantBadgeControl => DetailVariantBadge;
    internal TextBlock NameTextControl => DetailNameText;
    internal TextBlock PackTextControl => DetailPackText;
    internal Border DataPreviewBoxControl => DataPreviewBox;
    internal Border DetailCardControl => DetailCard;
    internal TextBlock StatusTextControl => CopyStatusText;
    internal Border DataPreviewBoxPanel => DataPreviewBox;
    internal Button FavoriteButtonControl => FavoriteButton;
    internal bool FavoritesModeActive => _mode == IconGalleryMode.Favorites;
    internal bool RecentModeActive => _mode == IconGalleryMode.Recent;
    internal string StatusTextValue => CopyStatusText.Text ?? string.Empty;
    internal bool EmptyVisible => EmptyStatePanel.IsVisible;
    internal int FilteredCount => _filteredIcons.Count;
    internal int PageIndex => _pageIndex;
    internal int TotalPages => ComputeTotalPages();
    internal IReadOnlyList<IconCardItem> PageItems => _pageItems;
    internal IconCardItem? SelectedCard => _selectedItem;
    internal IconCatalogService Catalog => _catalog;
    internal Func<string, Task>? WriteClipboardOverride { get; set; }
    internal Task PendingSearchTask => _pendingSearchTask;

    internal void RunSearchNow() => RunSearch(resetPage: true);

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        try
        {
            _layoutCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _searchDebounceCts?.Cancel();
        _statusTimer.Stop();
        _statusTimer.Tick -= OnStatusTimerTick;
        IconItems.LayoutUpdated -= OnIconItemsLayoutUpdated;
        RootBorder.RemoveHandler(InputElement.KeyDownEvent, OnRootKeyDown);
        AttachedToVisualTree -= OnRootAttachedToVisualTree;

        IconItems.ItemsSource = null;
        TagsItems.ItemsSource = null;
        _pageItems = new List<IconCardItem>();
        _filteredIcons = new List<IconEntry>();
        _selectedItem = null;
        _layoutCts.Dispose();
        return ValueTask.CompletedTask;
    }

    private List<FilterOption> BuildPackFilterOptions()
    {
        var list = new List<FilterOption> { new(Strings.all_packs.CurrentValue, null) };
        foreach (var pack in _catalog.Packs)
        {
            list.Add(new FilterOption(PackLabels.Format(pack), pack));
        }

        return list;
    }

    private void ReloadVariantOptions(string? selectedPack, string? selectedVariant)
    {
        var options = new List<FilterOption> { new(Strings.all_variants.CurrentValue, null) };
        options.AddRange(_catalog.GetVariants(selectedPack).Select(v => new FilterOption(v, v)));
        VariantBox.ItemsSource = options;
        var index = selectedVariant is null ? 0 : options.FindIndex(o => string.Equals(o.Value, selectedVariant, StringComparison.Ordinal));
        VariantBox.SelectedIndex = index >= 0 ? index : 0;
    }

    private void ApplyFormatSelection(IconExportFormat format, bool persist)
    {
        _exportFormat = format;
        SetActiveClass(FormatSvgButton, format == IconExportFormat.Svg);
        SetActiveClass(FormatPathButton, format == IconExportFormat.Path);
        if (persist)
        {
            _catalog.SetDefaultFormat(format);
        }

        UpdateDetails();
    }

    private void ApplyModeSelection(IconGalleryMode mode, bool search = true)
    {
        _mode = mode;
        SetActiveClass(AllModeButton, mode == IconGalleryMode.All);
        SetActiveClass(FavFilterButton, mode == IconGalleryMode.Favorites);
        SetActiveClass(RecentFilterButton, mode == IconGalleryMode.Recent);
        if (search)
        {
            RunSearch(resetPage: true);
        }
    }

    private static void SetActiveClass(Button button, bool active)
    {
        if (active && !button.Classes.Contains("active"))
        {
            button.Classes.Add("active");
        }
        else if (!active && button.Classes.Contains("active"))
        {
            button.Classes.Remove("active");
        }
    }

    private void ScheduleSearch()
    {
        if (_disposed)
        {
            return;
        }

        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_layoutCts.Token);
        _searchDebounceCts = cts;
        _pendingSearchTask = RunDebouncedSearchAsync(cts.Token);
    }

    private async Task RunDebouncedSearchAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(110, token).ConfigureAwait(false);
            await _context.Dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested && !_disposed)
                {
                    RunSearch(resetPage: true);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _pluginContext.Log.Warn($"图标搜索更新失败：{ex.GetType().Name}");
        }
    }

    private void RunSearch(bool resetPage, string? preferredQualifiedName = null)
    {
        if (_disposed)
        {
            return;
        }

        _searchDebounceCts?.Cancel();

        ISet<string>? restrictTo = null;
        var orderByRecents = false;
        if (_mode == IconGalleryMode.Favorites)
        {
            restrictTo = new HashSet<string>(_catalog.Favorites, StringComparer.Ordinal);
        }
        else if (_mode == IconGalleryMode.Recent)
        {
            restrictTo = new HashSet<string>(_catalog.Recents, StringComparer.Ordinal);
            orderByRecents = true;
        }

        _filteredIcons = _catalog.Search(_query, _selectedPack, _selectedVariant, _searchField, restrictTo, orderByRecents).ToList();

        if (resetPage)
        {
            _pageIndex = 0;
        }
        else
        {
            _pageIndex = Math.Clamp(_pageIndex, 0, Math.Max(0, ComputeTotalPages() - 1));
        }

        RenderCurrentPage(preferredQualifiedName);
    }
    private int ComputeTotalPages() =>
        _filteredIcons.Count == 0 ? 0 : (int)Math.Ceiling((double)_filteredIcons.Count / _catalog.PageSize);

    private void RenderCurrentPage(string? preferredQualifiedName = null)
    {
        var previousSelected = _selectedItem?.Entry.QualifiedName;
        if (_selectedItem is not null)
        {
            _selectedItem.IsSelected = false;
        }

        var pageSize = _catalog.PageSize;
        var start = _filteredIcons.Count == 0 ? 0 : _pageIndex * pageSize;
        var count = Math.Max(0, Math.Min(pageSize, _filteredIcons.Count - start));
        var cards = new List<IconCardItem>(count);
        for (var i = 0; i < count; i++)
        {
            var entry = _filteredIcons[start + i];
            cards.Add(new IconCardItem(entry, _catalog.IsFavorite(entry.QualifiedName)));
        }

        _pageItems = cards;
        IconItems.ItemsSource = _pageItems;

        GallerySummaryText.Text = string.Format(
            CultureInfo.CurrentCulture,
            Strings.gallery_subtitle_format.CurrentValue,
            _catalog.TotalCount.ToString("N0", CultureInfo.CurrentCulture),
            _catalog.Packs.Count);

        var totalPages = ComputeTotalPages();
        var currentPage = totalPages == 0 ? 0 : _pageIndex + 1;
        PageStatusText.Text = string.Format(CultureInfo.CurrentCulture, Strings.page_status_format.CurrentValue, currentPage, totalPages);
        PrevPageButton.IsEnabled = _pageIndex > 0;
        NextPageButton.IsEnabled = _pageIndex >= 0 && _pageIndex < totalPages - 1;

        RangeCountText.Text = _filteredIcons.Count == 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.total_count_format.CurrentValue, "0")
            : string.Format(
                CultureInfo.CurrentCulture,
                Strings.range_count_format.CurrentValue,
                start + 1,
                start + count,
                _filteredIcons.Count.ToString("N0", CultureInfo.CurrentCulture));

        EmptyStatePanel.IsVisible = _pageItems.Count == 0;
        if (_pageItems.Count == 0)
        {
            EmptyTitleText.Text = _mode switch
            {
                IconGalleryMode.Favorites => Strings.favorites_empty_title.CurrentValue,
                IconGalleryMode.Recent => Strings.recent_empty_title.CurrentValue,
                _ => Strings.empty_title.CurrentValue,
            };
            EmptyHintText.Text = _mode switch
            {
                IconGalleryMode.Favorites => Strings.favorites_empty_hint.CurrentValue,
                IconGalleryMode.Recent => Strings.recent_empty_hint.CurrentValue,
                _ => Strings.empty_hint.CurrentValue,
            };
            EmptyActionButton.IsVisible = _mode == IconGalleryMode.All || !string.IsNullOrWhiteSpace(_query) || _selectedPack is not null || _selectedVariant is not null;
        }

        var targetQualified = preferredQualifiedName ?? previousSelected;
        var targetIndex = 0;
        if (targetQualified is not null)
        {
            var found = _pageItems.FindIndex(item => string.Equals(item.Entry.QualifiedName, targetQualified, StringComparison.Ordinal));
            if (found >= 0)
            {
                targetIndex = found;
            }
        }

        if (_pageItems.Count > 0)
        {
            ApplySelection(targetIndex, bringIntoView: false);
        }
        else
        {
            _selectedItem = null;
            UpdateDetails();
        }

        UpdateGridColumns();
    }

    private void ApplySelection(int pageIndex, bool bringIntoView)
    {
        if (pageIndex < 0 || pageIndex >= _pageItems.Count)
        {
            return;
        }

        if (_selectedItem is not null && !ReferenceEquals(_selectedItem, _pageItems[pageIndex]))
        {
            _selectedItem.IsSelected = false;
        }

        _selectedItem = _pageItems[pageIndex];
        _selectedItem.IsSelected = true;
        UpdateDetails();

        if (bringIntoView)
        {
            BringCardIntoView(pageIndex);
        }
    }

    private void BringCardIntoView(int pageIndex)
    {
        void Scroll() => IconItems.ContainerFromIndex(pageIndex)?.BringIntoView();

        if (IconItems.ContainerFromIndex(pageIndex) is { } container)
        {
            container.BringIntoView();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                {
                    Scroll();
                }
            }, DispatcherPriority.Background);
        }
    }

    private void MoveSelection(int delta)
    {
        if (_pageItems.Count == 0)
        {
            return;
        }

        var currentIndex = _selectedItem is null ? -1 : _pageItems.IndexOf(_selectedItem);
        var nextIndex = Math.Clamp((currentIndex < 0 ? 0 : currentIndex) + delta, 0, _pageItems.Count - 1);
        ApplySelection(nextIndex, bringIntoView: true);
    }

    private void ChangePage(int direction)
    {
        var totalPages = ComputeTotalPages();
        if (totalPages <= 0)
        {
            return;
        }

        var nextPage = Math.Clamp(_pageIndex + direction, 0, totalPages - 1);
        if (nextPage == _pageIndex)
        {
            return;
        }

        _pageIndex = nextPage;
        RenderCurrentPage();
        GridScroll.Offset = new Vector(0, 0);
    }

    private void OnIconItemsLayoutUpdated(object? sender, EventArgs e) => UpdateGridColumns();

    private void UpdateGridColumns()
    {
        var viewportWidth = GridScroll.Viewport.Width;
        if (viewportWidth <= 0)
        {
            return;
        }

        // 右侧预留 12px 给悬浮滚动条，避免末列卡片描边与滚动条叠在一起。
        IconItems.Width = Math.Max(240, viewportWidth - 12);
        var columns = Math.Clamp((int)Math.Floor((IconItems.Width - 8) / 116), 3, 12);
        _columns = columns;
        if (IconItems.ItemsPanelRoot is UniformGrid grid && grid.Columns != columns)
        {
            grid.Columns = columns;
        }
    }

    private void UpdateDetails()
    {
        var entry = _selectedItem?.Entry;
        if (entry is null || _selectedItem is null)
        {
            PreviewPath.DataContext = null;
            DetailNameText.Text = "—";
            ToolTip.SetTip(DetailNameText, (object?)null);
            DetailPackText.Text = string.Empty;
            DetailVariantText.Text = string.Empty;
            TagsItems.ItemsSource = null;
            TagsItems.IsVisible = false;
            CopyDataButton.IsEnabled = false;
            DataPreviewText.Text = string.Empty;
            FavoriteButton.IsEnabled = false;
            FavoriteStarIcon.Fill = MutedStar;
            CopyStatusText.Text = string.Empty;
            return;
        }

        CopyDataButton.IsEnabled = true;
        FavoriteButton.IsEnabled = true;

        PreviewPath.DataContext = entry;
        PreviewPath.Fill = _selectedSwatch.Brush;
        PreviewPath.Width = PreviewSize;
        PreviewPath.Height = PreviewSize;

        DetailNameText.Text = entry.Name;
        ToolTip.SetTip(DetailNameText, entry.QualifiedName);
        DetailPackText.Text = PackLabels.Format(entry.Pack);
        DetailVariantText.Text = entry.Variant;

        var tags = entry.Tags.Take(24).Select(static tag => new TagChipItem(tag)).ToList();
        TagsItems.ItemsSource = tags;
        TagsItems.IsVisible = tags.Count > 0;

        var isFav = _catalog.IsFavorite(entry.QualifiedName);
        FavoriteStarIcon.Fill = isFav ? GoldStar : MutedStar;
        ToolTip.SetTip(FavoriteButton, isFav ? Strings.favorite_remove.CurrentValue : Strings.favorite_add.CurrentValue);

        UpdateDataPreview();
    }

    private void UpdateDataPreview()
    {
        UpdateDataPreviewText();
        ToolTip.SetTip(CopyDataButton, _exportFormat == IconExportFormat.Svg
            ? Strings.copy_svg_hint.CurrentValue
            : Strings.copy_path_hint.CurrentValue);
    }

    private void UpdateDataPreviewText()
    {
        var entry = _selectedItem?.Entry;
        if (entry is null)
        {
            DataPreviewText.Text = string.Empty;
            return;
        }

        var full = IconExportFormats.Export(entry, _exportFormat, _selectedSwatch.Hex);
        // 按数据预览框当前可用高度估算可容纳字符数，让预览刚好铺满可见区域；复制时仍取完整字符串。
        var height = DataPreviewBox.Bounds.Height > 0 ? DataPreviewBox.Bounds.Height : 90;
        var width = DataPreviewBox.Bounds.Width > 0 ? DataPreviewBox.Bounds.Width : 200;
        var lines = Math.Clamp((int)Math.Floor((height - 14) / 16.0), 2, 12);
        var charsPerLine = Math.Max(24, (int)Math.Floor((width - 26) / 6.0));
        var charBudget = lines * charsPerLine;
        DataPreviewText.Text = full.Length > charBudget ? full[..charBudget] : full;
        ToolTip.SetTip(DataPreviewText, full.Length > 900 ? full[..900] + "…" : full);
    }

    private async Task CopySelectedAsync()
    {
        var entry = _selectedItem?.Entry;
        if (entry is null || _disposed)
        {
            return;
        }

        var format = _exportFormat;
        var formatShort = format == IconExportFormat.Svg ? "SVG" : "Path";
        var payload = IconExportFormats.Export(entry, format, _selectedSwatch.Hex);

        try
        {
            if (WriteClipboardOverride is { } writer)
            {
                await writer(payload).ConfigureAwait(true);
            }
            else
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                    ?? throw new InvalidOperationException(Strings.clipboard_unavailable.CurrentValue);
                await clipboard.SetTextAsync(payload).ConfigureAwait(true);
            }

            _catalog.RecordExported(entry.QualifiedName);
            CopyStatusText.Text = string.Format(CultureInfo.CurrentCulture, Strings.copied_format.CurrentValue, formatShort);
            CopyToast.IsVisible = true;
            _statusTimer.Stop();
            _statusTimer.Start();
        }
        catch (Exception ex)
        {
            _pluginContext.Log.Warn($"导出图标到剪贴板失败：{ex.GetType().Name}");
            CopyStatusText.Text = Strings.copy_failed.CurrentValue;
            CopyToast.IsVisible = true;
            _statusTimer.Stop();
            _statusTimer.Start();
        }
    }

    private void UpdateClearButtonVisibility() =>
        ClearSearchButton.IsVisible = !string.IsNullOrEmpty(SearchInputBox.Text);

    private void FocusSearchBoxCaretEnd()
    {
        try
        {
            if (SearchInputBox.Focus())
            {
                SearchInputBox.CaretIndex = SearchInputBox.Text?.Length ?? 0;
            }
        }
        catch (Exception)
        {
            // 面板卸载阶段忽略焦点请求。
        }
    }

    private bool IsFocusInsideLayout()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.FocusManager?.GetFocusedElement() is not Visual focused)
        {
            return false;
        }

        return ReferenceEquals(focused, this) || Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(this, focused);
    }

    private void OnRootAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _ = EnsureInitialFocusAsync();
    }

    private async Task EnsureInitialFocusAsync()
    {
        try
        {
            await _context.Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && !IsFocusInsideLayout())
                {
                    FocusSearchBoxCaretEnd();
                }
            }).ConfigureAwait(false);

            await Task.Delay(180, _layoutCts.Token).ConfigureAwait(false);
            await _context.Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && !IsFocusInsideLayout())
                {
                    FocusSearchBoxCaretEnd();
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // 宿主未挂载或已关闭时忽略。
        }
    }

    private void OnSearchBoxTextChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateClearButtonVisibility();
        if (_disposed)
        {
            return;
        }

        // Avalonia 的 TextBox.TextChanged 可能延迟投递，与已处理文本一致时直接忽略，避免过期回调重置页码或重复搜索。
        var text = SearchInputBox.Text ?? string.Empty;
        if (string.Equals(text, _query, StringComparison.Ordinal))
        {
            return;
        }

        _query = text;
        ScheduleSearch();
    }

    private void OnPackSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilterEvents || _disposed)
        {
            return;
        }

        _selectedPack = (PackBox.SelectedItem as FilterOption)?.Value;
        _suppressFilterEvents = true;
        try
        {
            ReloadVariantOptions(_selectedPack, null);
            _selectedVariant = null;
        }
        finally
        {
            _suppressFilterEvents = false;
        }

        RunSearch(resetPage: true);
    }

    private void OnVariantSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilterEvents || _disposed)
        {
            return;
        }

        _selectedVariant = (VariantBox.SelectedItem as FilterOption)?.Value;
        RunSearch(resetPage: true);
    }

    private void OnFieldSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilterEvents || _disposed)
        {
            return;
        }

        _searchField = (FieldBox.SelectedItem as FilterOption)?.Value switch
        {
            "name" => IconSearchField.Name,
            "tag" => IconSearchField.Tag,
            _ => IconSearchField.All,
        };
        RunSearch(resetPage: true);
    }

    private void OnPageSizeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilterEvents || _disposed)
        {
            return;
        }

        if (int.TryParse((PageSizeBox.SelectedItem as FilterOption)?.Value, out var size))
        {
            _catalog.SetPageSize(size);
            _pageIndex = 0;
            RenderCurrentPage();
        }
    }

    private void OnStatusTimerTick(object? sender, EventArgs e)
    {
        _statusTimer.Stop();
        CopyStatusText.Text = string.Empty;
        CopyToast.IsVisible = false;
    }

    private void OnAllModeClick(object? sender, RoutedEventArgs e) => ApplyModeSelection(IconGalleryMode.All);

    private void OnFavFilterClick(object? sender, RoutedEventArgs e) => ApplyModeSelection(IconGalleryMode.Favorites);

    private void OnRecentFilterClick(object? sender, RoutedEventArgs e) => ApplyModeSelection(IconGalleryMode.Recent);

    private void OnFormatButtonClick(object? sender, RoutedEventArgs e)
    {
        var format = ReferenceEquals(sender, FormatPathButton) ? IconExportFormat.Path : IconExportFormat.Svg;
        ApplyFormatSelection(format, persist: true);
    }

    private void OnResetFiltersClick(object? sender, RoutedEventArgs e) => ResetAllFilters();

    internal void ResetAllFilters()
    {
        _suppressFilterEvents = true;
        try
        {
            SearchInputBox.Text = string.Empty;
            PackBox.SelectedIndex = 0;
            ReloadVariantOptions(null, null);
            FieldBox.SelectedIndex = 0;
        }
        finally
        {
            _suppressFilterEvents = false;
        }

        _query = string.Empty;
        _selectedPack = null;
        _selectedVariant = null;
        _searchField = IconSearchField.All;
        ApplyModeSelection(IconGalleryMode.All, search: false);
        UpdateClearButtonVisibility();
        RunSearch(resetPage: true);
        FocusSearchBoxCaretEnd();
    }

    private void OnPrevPageClick(object? sender, RoutedEventArgs e) => ChangePage(-1);

    private void OnNextPageClick(object? sender, RoutedEventArgs e) => ChangePage(1);

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        SearchInputBox.Text = string.Empty;
        _query = string.Empty;
        UpdateClearButtonVisibility();
        RunSearch(resetPage: true);
        FocusSearchBoxCaretEnd();
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e) => _ = CopySelectedAsync();

    private void OnFavoriteClick(object? sender, RoutedEventArgs e)
    {
        var entry = _selectedItem?.Entry;
        if (entry is null)
        {
            return;
        }

        _catalog.ToggleFavorite(entry.QualifiedName);
        RefreshFavoriteFlags();
    }

    private void RefreshFavoriteFlags()
    {
        foreach (var card in _pageItems)
        {
            card.IsFavorite = _catalog.IsFavorite(card.Entry.QualifiedName);
        }

        if (_mode == IconGalleryMode.Favorites)
        {
            RunSearch(resetPage: false);
        }
        else
        {
            UpdateDetails();
        }
    }

    private void OnCardFavoriteClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: IconCardItem item })
        {
            return;
        }

        _catalog.ToggleFavorite(item.Entry.QualifiedName);
        item.IsFavorite = _catalog.IsFavorite(item.Entry.QualifiedName);
        if (_mode == IconGalleryMode.Favorites)
        {
            RunSearch(resetPage: false, item.Entry.QualifiedName);
        }
        else if (ReferenceEquals(_selectedItem, item))
        {
            UpdateDetails();
        }
    }

    private void OnColorSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ColorSwatchItem swatch })
        {
            return;
        }

        _selectedSwatch = swatch;
        foreach (var item in _swatches)
        {
            item.IsSelected = ReferenceEquals(item, swatch);
        }

        PreviewPath.Fill = swatch.Brush;
        _catalog.SetPreviewColor(swatch.Hex);
        UpdateDataPreview();
    }

    private void OnTagChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TagChipItem tag })
        {
            return;
        }

        e.Handled = true;
        SearchInputBox.Text = tag.Tag;
        _query = tag.Tag;
        UpdateClearButtonVisibility();
        RunSearch(resetPage: true);
        FocusSearchBoxCaretEnd();
    }

    private static bool IsFromNestedButton(object? source, Visual cardBorder)
    {
        for (var visual = source as Visual; visual is not null && !ReferenceEquals(visual, cardBorder); visual = visual.GetVisualParent())
        {
            if (visual is Button)
            {
                return true;
            }
        }

        return false;
    }

    private void SelectCardFromEvent(object? sender, object? source)
    {
        if (sender is not Border { DataContext: IconCardItem item } border || IsFromNestedButton(source, border))
        {
            return;
        }

        var index = _pageItems.IndexOf(item);
        if (index >= 0)
        {
            ApplySelection(index, bringIntoView: false);
        }
    }

    private void OnCardTapped(object? sender, TappedEventArgs e) => SelectCardFromEvent(sender, e.Source);

    private void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        SelectCardFromEvent(sender, e.Source);
        if (sender is Visual cardBorder && IsFromNestedButton(e.Source, cardBorder))
        {
            return;
        }

        _ = CopySelectedAsync();
    }

    private static bool IsInsideOpenComboBox(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }
        }

        return false;
    }

    private void OnRootKeyDown(object? sender, KeyEventArgs e)
    {
        if (_disposed || IsInsideOpenComboBox(e.Source))
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                MoveSelection(_columns);
                break;
            case Key.Up:
                e.Handled = true;
                MoveSelection(-_columns);
                break;
            case Key.Right when e.Source is not TextBox:
                e.Handled = true;
                MoveSelection(1);
                break;
            case Key.Left when e.Source is not TextBox:
                e.Handled = true;
                MoveSelection(-1);
                break;
            case Key.PageDown:
                e.Handled = true;
                ChangePage(1);
                break;
            case Key.PageUp:
                e.Handled = true;
                ChangePage(-1);
                break;
            case Key.Enter:
                e.Handled = true;
                _ = CopySelectedAsync();
                break;
        }
    }
}