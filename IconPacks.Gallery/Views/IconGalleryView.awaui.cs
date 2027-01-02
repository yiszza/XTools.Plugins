using System.Globalization;
using AwAUI.UI;
using AwAUI.Platform;
using AwAUI.Svg;
using Echoes;
using IconPacks.Gallery.Localization;
using IconPacks.Gallery.Services;
using IconPacks.Tags;
using XTools.Contracts;

namespace IconPacks.Gallery.Views;

internal enum IconGalleryMode
{
    All,
    Favorites,
    Recent,
}

internal static class Paths
{
    public const string Grid = "M4 3h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1zm10 0h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1h-6a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1zM4 13h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-6a1 1 0 0 1 1-1zm10 0h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1h-6a1 1 0 0 1-1-1v-6a1 1 0 0 1 1-1z";
    public const string Search = "M10.5 3a7.5 7.5 0 1 0 4.61 13.4l3.7 3.7a1 1 0 0 0 1.4-1.4l-3.7-3.7A7.5 7.5 0 0 0 10.5 3zm-5.5 7.5a5.5 5.5 0 1 1 11 0 5.5 5.5 0 0 1-11 0z";
    public const string Close = "M6.4 5L5 6.4 10.6 12 5 17.6 6.4 19 12 13.4 17.6 19 19 17.6 13.4 12 19 6.4 17.6 5 12 10.6z";
    public const string Copy = "M16 1H4a2 2 0 0 0-2 2v14h2V3h12V1zm3 4H8a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h11a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2zm0 16H8V7h11v14z";
    public const string ChevronLeft = "M15.41 7.41L14 6l-6 6 6 6 1.41-1.41L10.83 12z";
    public const string ChevronRight = "M8.59 16.59L10 18l6-6-6-6-1.41 1.41L13.17 12z";
    public const string Star = "M12 17.27L18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z";

}

public partial class IconGalleryView : Component
{
    public Node RenderNodes() => Build();

    public const int GridColumns = 5;
    internal const double PreviewSize = 72;

    private static readonly string[] PaletteHexes =
        { "#0067C0", "#1F1F1F", "#FFFFFF", "#D13438", "#107C10", "#8764B8", "#CA5010" };

    private ILayoutContext? _context;
    private IPluginContext? _pluginContext;
    private IconCatalogService? _catalog;
    private CancellationTokenSource _layoutCts = new();
    private readonly ScrollController _gridScroll = new();
    private readonly Ref<Element> _searchRef = new();

    private string _searchText = string.Empty;
    private string _query = string.Empty;
    private string? _selectedPack;
    private string? _selectedVariant;
    private IconSearchField _searchField = IconSearchField.All;
    private IconGalleryMode _mode = IconGalleryMode.All;
    private IconExportFormat _exportFormat = IconExportFormat.Path;

    private List<FilterOption> _packOptions = new();
    private List<FilterOption> _variantOptions = new();
    private List<FilterOption> _fieldOptions = new();
    private List<FilterOption> _pageSizeOptions = new();
    private int _packIndex;
    private int _variantIndex;
    private int _fieldIndex;
    private int _pageSizeIndex;

    private List<IconEntry> _filteredIcons = new();
    private List<IconCardItem> _pageItems = new();
    private IconCardItem? _selectedItem;
    private readonly List<ColorSwatchItem> _swatches = new();
    private ColorSwatchItem _selectedSwatch = null!;
    private int _pageIndex;

    private CancellationTokenSource? _searchDebounceCts;
    private Task _pendingSearchTask = Task.CompletedTask;
    private int _statusVersion;
    private bool _dataPreviewHovered;
    private bool _searchFocused;
    private string _statusText = string.Empty;
    private double _previewBoxWidth = 200;
    private double _previewBoxHeight = 90;
    private bool _disposed;

    internal Action? RefreshRequested { get; set; }
    private bool _started;

    private void RequestRender()
    {
        if (!_disposed) RefreshRequested?.Invoke();
    }

    public IconGalleryView()
    {
        PluginStyles.EnsureRegistered();
        _selectedSwatch = new ColorSwatchItem(PaletteHexes[0], 0) { IsSelected = true };
        _swatches.Add(_selectedSwatch);
        InitializeDefaultOptions();
    }

    internal IconGalleryView(ILayoutContext context, IPluginContext pluginContext, IconCatalogService catalog, string initialQuery)
        : this()
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _pluginContext = pluginContext ?? throw new ArgumentNullException(nameof(pluginContext));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _layoutCts.Dispose();
        _layoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        _query = initialQuery?.Trim() ?? string.Empty;
        _searchText = _query;
        _exportFormat = _catalog.DefaultFormat;

        _packOptions = BuildPackFilterOptions();
        _packIndex = 0;
        ReloadVariantOptions(null, null);
        _fieldOptions = new List<FilterOption>
        {
            new FilterOption(Strings.field_all.CurrentValue, "all"),
            new FilterOption(Strings.field_name.CurrentValue, "name"),
            new FilterOption(Strings.field_tag.CurrentValue, "tag"),
        };
        _fieldIndex = 0;
        _pageSizeOptions = IconCatalogService.SupportedPageSizes
            .Select(size => new FilterOption(size.ToString(CultureInfo.InvariantCulture), size.ToString(CultureInfo.InvariantCulture)))
            .ToList();
        var psIndex = Array.IndexOf(IconCatalogService.SupportedPageSizes, _catalog.PageSize);
        _pageSizeIndex = psIndex >= 0 ? psIndex : 0;

        _swatches.Clear();
        for (var i = 0; i < PaletteHexes.Length; i++) _swatches.Add(new ColorSwatchItem(PaletteHexes[i], i));
        _selectedSwatch = _swatches.FirstOrDefault(s => string.Equals(s.Hex, _catalog.PreviewColorHex, StringComparison.OrdinalIgnoreCase))
            ?? new ColorSwatchItem(_catalog.PreviewColorHex, -1);
        if (!_swatches.Contains(_selectedSwatch)) _swatches.Add(_selectedSwatch);
        _selectedSwatch.IsSelected = true;

        _mode = IconGalleryMode.All;
        RunSearch(resetPage: true);
    }

    private void InitializeDefaultOptions()
    {
        _packOptions = new List<FilterOption> { new FilterOption(Strings.all_packs.CurrentValue, null) };
        _variantOptions = new List<FilterOption> { new FilterOption(Strings.all_variants.CurrentValue, null) };
        _fieldOptions = new List<FilterOption>
        {
            new FilterOption(Strings.field_all.CurrentValue, "all"),
            new FilterOption(Strings.field_name.CurrentValue, "name"),
            new FilterOption(Strings.field_tag.CurrentValue, "tag"),
        };
        _pageSizeOptions = IconCatalogService.SupportedPageSizes
            .Select(size => new FilterOption(size.ToString(CultureInfo.InvariantCulture), size.ToString(CultureInfo.InvariantCulture)))
            .ToList();
    }

    // ---- ILayout surface (invoked through IconGalleryLayout adapter) ----
    internal string? LayoutPlaceholder => null;

    internal void ReceiveSearchText(string text)
    {
        if (_disposed) return;
        _searchText = text ?? string.Empty;
        _query = _searchText.Trim();
        ScheduleSearch();
        RequestRender();
    }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        // 先退订共享 Echoes 事件，任何 CTS 清理异常都不能阻止释放插件引用。
        TranslationProvider.OnCultureChanged -= OnCultureChanged;
        var debounce = _searchDebounceCts;
        _searchDebounceCts = null;
        if (debounce is not null)
        {
            try { debounce.Cancel(); } catch (ObjectDisposedException) { }
            try { debounce.Dispose(); } catch (ObjectDisposedException) { }
        }
        try { _layoutCts.Cancel(); } catch (ObjectDisposedException) { }
        _filteredIcons = new List<IconEntry>();
        _pageItems = new List<IconCardItem>();
        _selectedItem = null;
        _statusText = string.Empty;
        try { if (_searchRef.Current is InputElement inp) inp.Blur(); } catch { }
        RefreshRequested = null;
        try { _layoutCts.Dispose(); } catch (ObjectDisposedException) { }
    }

    internal void StartView()
    {
        if (_started || _disposed) return;
        _started = true;
        TranslationProvider.OnCultureChanged += OnCultureChanged;
        _ = EnsureInitialFocusAsync();
        MeasurePreviewBoxSoon();
    }

    protected override void OnUnmount()
    {
        DisposeView();
        base.OnUnmount();
    }

    private void OnCultureChanged(object? sender, CultureInfo e)
    {
        if (_disposed) return;
        if (_catalog is not null)
        {
            var currentPack = _selectedPack;
            var currentVariant = _selectedVariant;
            _packOptions = BuildPackFilterOptions();
            _packIndex = Math.Max(0, _packOptions.FindIndex(o => string.Equals(o.Value, currentPack, StringComparison.Ordinal)));
            ReloadVariantOptions(currentPack, currentVariant);
            var fieldVal = _searchField switch { IconSearchField.Name => "name", IconSearchField.Tag => "tag", _ => "all" };
            _fieldOptions = new List<FilterOption>
            {
                new FilterOption(Strings.field_all.CurrentValue, "all"),
                new FilterOption(Strings.field_name.CurrentValue, "name"),
                new FilterOption(Strings.field_tag.CurrentValue, "tag"),
            };
            _fieldIndex = Math.Max(0, _fieldOptions.FindIndex(o => o.Value == fieldVal));
        }
        RequestRender();
    }

    private async Task EnsureInitialFocusAsync()
    {
        try
        {
            await Task.Delay(110, _layoutCts.Token).ConfigureAwait(false);
            await _context!.Dispatcher.InvokeAsync(() => { if (!_disposed && !IsFocusInsidePluginRoot()) FocusSearchBoxCaretEnd(); }).ConfigureAwait(false);
            await Task.Delay(160, _layoutCts.Token).ConfigureAwait(false);
            await _context!.Dispatcher.InvokeAsync(() => { if (!_disposed && !IsFocusInsidePluginRoot()) FocusSearchBoxCaretEnd(); }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
    }

    private bool IsFocusInsidePluginRoot()
    {
        for (Element? cur = _searchRef.Current; cur is not null; cur = cur.Parent)
        {
            if (cur.HasClass("ipg-root")) return SubtreeHasFocus(cur);
        }
        return false;
    }

    private static bool SubtreeHasFocus(Element el)
    {
        if (el.IsFocused) return true;
        foreach (var child in el.Children) if (SubtreeHasFocus(child)) return true;
        return false;
    }

    private void FocusSearchBoxCaretEnd()
    {
        if (_disposed || _searchRef.Current is not InputElement field) return;
        try
        {
            field.Focus();
            var len = field.Value?.Length ?? 0;
            field.SetSelectionRange(len, len);
        }
        catch { }
    }

    private void MeasurePreviewBoxSoon()
    {
        var token = _layoutCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token).ConfigureAwait(false);
                await _context!.Dispatcher.InvokeAsync(CheckPreviewSize).ConfigureAwait(false);
                await Task.Delay(250, token).ConfigureAwait(false);
                await _context!.Dispatcher.InvokeAsync(CheckPreviewSize).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    private void CheckPreviewSize()
    {
        if (_disposed || _previewBoxRef.Current is not { } el) return;
        var rect = el.GetBoundingClientRect();
        if (rect.Width > 0 && rect.Height > 0 && (Math.Abs(rect.Width - _previewBoxWidth) > 2 || Math.Abs(rect.Height - _previewBoxHeight) > 2))
        {
            _previewBoxWidth = rect.Width;
            _previewBoxHeight = rect.Height;
            RequestRender();
        }
    }

    private readonly Ref<Element> _previewBoxRef = new();

    // ---- Theme helpers ----
    private string ThemeVar(string name, string fallback)
    {
        try
        {
            return _context?.ResolveThemeColor(name, fallback) ?? fallback;
        }
        catch { return fallback; }
    }

    internal string AccentHex => ThemeVar("--xt-accent", "#0067C0");
    internal string AccentInkHex => ThemeVar("--xt-accent-ink", "#005A9C");
    internal string InkHex => ThemeVar("--xt-ink", "#1A1A1A");
    internal string SecondaryHex => ThemeVar("--xt-secondary", "#5F5F5F");
    internal string TertiaryHex => ThemeVar("--xt-tertiary", "#8A8A8A");

    internal SvgDocument? UiDoc(string path, string fillHex) =>
        PathPreviewSvg.IconDocument(path, fillHex);

    internal SvgDocument? SwatchCircleDoc(string hex) =>
        PathPreviewSvg.PathDocument("M10 0A10 10 0 1 0 10 20A10 10 0 1 0 10 0Z", "0 0 20 20", hex);

    internal SvgDocument? CardIconDoc(IconCardItem item)
    {
        var color = item.IsSelected ? AccentInkHex : InkHex;
        return PathPreviewSvg.PathDocument(item.PathInfo.CleanPathData, item.PathInfo.ViewBoxText, color);
    }

    internal SvgDocument? StarDoc(bool favorite, bool detail)
    {
        if (favorite) return PathPreviewSvg.IconDocument(Paths.Star, "#F0A020");
        return detail
            ? PathPreviewSvg.IconDocument(Paths.Star, "#909090")
            : PathPreviewSvg.IconDocument(Paths.Star, "#888888", 0.431);
    }

    internal SvgDocument? PreviewDoc => _selectedItem is null
        ? null
        : PathPreviewSvg.PathDocument(_selectedItem.PathInfo.CleanPathData, _selectedItem.PathInfo.ViewBoxText, _selectedSwatch.Hex);

    private static string FilterItemText(object? o) => o is FilterOption f ? f.Label : o?.ToString() ?? string.Empty;

    // ---- Computed view state ----
    private string SearchBoxClass => _searchFocused ? "ipg-search is-focused" : "ipg-search";

    private static string ModeClassFor(IconGalleryMode current, IconGalleryMode target) =>
        current == target ? "ipg-seg is-active" : "ipg-seg";
    private string ModeClass(IconGalleryMode target) => ModeClassFor(_mode, target);

    private static string CardClassOf(IconCardItem item) => item.IsSelected ? "ipg-card is-selected" : "ipg-card";
    private static string CardClass(IconCardItem item) => CardClassOf(item);

    private static string SwatchClassOf(ColorSwatchItem s) =>
        "ipg-swatch" + (s.PaletteIndex >= 0 ? " ipg-sw-" + s.PaletteIndex.ToString(CultureInfo.InvariantCulture) : " ipg-sw-custom") + (s.IsSelected ? " is-selected" : "");
    private static string SwatchClass(ColorSwatchItem s) => SwatchClassOf(s);

    private string FormatClass(IconExportFormat format) =>
        _exportFormat == format ? "ipg-fmt is-active" : "ipg-fmt";

    internal string SummaryText => string.Format(
        CultureInfo.CurrentCulture,
        Strings.gallery_subtitle_format.CurrentValue,
        (_catalog?.TotalCount ?? 0).ToString("N0", CultureInfo.CurrentCulture),
        _catalog?.Packs.Count ?? 0);

    internal string RangeText
    {
        get
        {
            var pageSize = _catalog?.PageSize ?? 120;
            var start = _filteredIcons.Count == 0 ? 0 : _pageIndex * pageSize;
            var count = Math.Max(0, Math.Min(pageSize, _filteredIcons.Count - start));
            return _filteredIcons.Count == 0
                ? string.Format(CultureInfo.CurrentCulture, Strings.total_count_format.CurrentValue, "0")
                : string.Format(CultureInfo.CurrentCulture, Strings.range_count_format.CurrentValue, start + 1, start + count, _filteredIcons.Count.ToString("N0", CultureInfo.CurrentCulture));
        }
    }

    internal string PageStatus
    {
        get
        {
            var totalPages = ComputeTotalPages();
            var currentPage = totalPages == 0 ? 0 : _pageIndex + 1;
            return string.Format(CultureInfo.CurrentCulture, Strings.page_status_format.CurrentValue, currentPage, totalPages);
        }
    }

    internal bool PrevEnabled => _pageIndex > 0;
    internal bool NextEnabled => _pageIndex >= 0 && _pageIndex < ComputeTotalPages() - 1;

    internal string EmptyTitle => _mode switch
    {
        IconGalleryMode.Favorites => Strings.favorites_empty_title.CurrentValue,
        IconGalleryMode.Recent => Strings.recent_empty_title.CurrentValue,
        _ => Strings.empty_title.CurrentValue,
    };

    internal string EmptyHint => _mode switch
    {
        IconGalleryMode.Favorites => Strings.favorites_empty_hint.CurrentValue,
        IconGalleryMode.Recent => Strings.recent_empty_hint.CurrentValue,
        _ => Strings.empty_hint.CurrentValue,
    };

    internal bool ShowEmptyAction => _mode == IconGalleryMode.All || !string.IsNullOrWhiteSpace(_query) || _selectedPack is not null || _selectedVariant is not null;

    internal string DetailName => _selectedItem?.Entry.Name ?? "—";
    internal string SelectedQualifiedName => _selectedItem?.Entry.QualifiedName ?? string.Empty;
    internal string DetailPack => _selectedItem is null ? string.Empty : PackLabels.Format(_selectedItem.Entry.Pack);
    internal string DetailVariant => _selectedItem?.Entry.Variant ?? string.Empty;
    internal bool IsSelectedFavorite => _selectedItem is not null && (_catalog?.IsFavorite(_selectedItem.Entry.QualifiedName) ?? false);
    internal string DetailStarTip => IsSelectedFavorite ? Strings.favorite_remove.CurrentValue : Strings.favorite_add.CurrentValue;
    internal IReadOnlyList<TagChipItem> CurrentTags => _selectedItem?.Entry.Tags.Take(24).Select(t => new TagChipItem(t)).ToList() ?? (IReadOnlyList<TagChipItem>)Array.Empty<TagChipItem>();
    internal string CopyTip => _exportFormat == IconExportFormat.Svg ? Strings.copy_svg_hint.CurrentValue : Strings.copy_path_hint.CurrentValue;

    internal string FullExportText => _selectedItem is null ? string.Empty : IconExportFormats.Export(_selectedItem.Entry, _exportFormat, _selectedSwatch.Hex);
    internal string DataPreviewText
    {
        get
        {
            var full = FullExportText;
            if (full.Length == 0) return string.Empty;
            var lines = Math.Clamp((int)Math.Floor((_previewBoxHeight - 14) / 16.0), 2, 12);
            var charsPerLine = Math.Max(24, (int)Math.Floor((_previewBoxWidth - 26) / 6.0));
            var budget = lines * charsPerLine;
            return full.Length > budget ? full[..budget] : full;
        }
    }

    // ---- Test/inspection surface ----
    internal string SearchText => _searchText;
    internal List<FilterOption> PackOptions => _packOptions;
    internal List<FilterOption> VariantOptions => _variantOptions;
    internal IReadOnlyList<FilterOption> FieldOptions => _fieldOptions;
    internal int PackIndex => _packIndex;
    internal int VariantIndex => _variantIndex;
    internal int FieldIndex => _fieldIndex;
    internal int PageSizeIndex => _pageSizeIndex;
    internal bool FormatSvgActive => _exportFormat == IconExportFormat.Svg;
    internal bool FormatPathActive => _exportFormat == IconExportFormat.Path;
    internal bool FavoritesModeActive => _mode == IconGalleryMode.Favorites;
    internal bool RecentModeActive => _mode == IconGalleryMode.Recent;
    internal string StatusTextValue => _statusText;
    internal bool EmptyVisible => _pageItems.Count == 0;
    internal int FilteredCount => _filteredIcons.Count;
    internal int PageIndex => _pageIndex;
    internal int TotalPages => ComputeTotalPages();
    internal IReadOnlyList<IconCardItem> PageItems => _pageItems;
    internal IconCardItem? SelectedCard => _selectedItem;
    internal IconCatalogService Catalog => _catalog!;
    internal bool DataPreviewHovered => _dataPreviewHovered;
    internal Func<string, Task>? WriteClipboardOverride { get; set; }
    internal Task PendingSearchTask => _pendingSearchTask;
    internal bool DispatchKeyForTest(string key, KeyModifiers modifiers, bool fromInput)
    {
        HandleKey(key, modifiers, fromInput, out var handled);
        return handled;
    }

    internal (double Width, double Height) RootSizeForTest()
    {
        for (Element? cur = _previewBoxRef.Current; cur is not null; cur = cur.Parent)
        {
            if (cur.HasClass("ipg-root"))
            {
                var r = cur.GetBoundingClientRect();
                return (r.Width, r.Height);
            }
        }
        return (0, 0);
    }

    internal void RunSearchNow() => RunSearch(resetPage: true);
    internal string SelectedSwatchHex => _selectedSwatch.Hex;
    internal void SetSearchTextForTest(string text) => ApplySearchText(text);

    // ---- Search and filtering ----
    private List<FilterOption> BuildPackFilterOptions()
    {
        var list = new List<FilterOption> { new FilterOption(Strings.all_packs.CurrentValue, null) };
        if (_catalog is null) return list;
        foreach (var pack in _catalog.Packs) list.Add(new FilterOption(PackLabels.Format(pack), pack));
        return list;
    }

    private void ReloadVariantOptions(string? selectedPack, string? selectedVariant)
    {
        _variantOptions = new List<FilterOption> { new FilterOption(Strings.all_variants.CurrentValue, null) };
        if (_catalog is not null) _variantOptions.AddRange(_catalog.GetVariants(selectedPack).Select(v => new FilterOption(v, v)));
        var index = selectedVariant is null ? 0 : _variantOptions.FindIndex(o => string.Equals(o.Value, selectedVariant, StringComparison.Ordinal));
        _variantIndex = index >= 0 ? index : 0;
        _selectedVariant = _variantIndex > 0 ? _variantOptions[_variantIndex].Value : null;
    }

    private void ScheduleSearch()
    {
        if (_disposed) return;
        var previous = _searchDebounceCts;
        _searchDebounceCts = null;
        if (previous is not null)
        {
            try { previous.Cancel(); } catch (ObjectDisposedException) { }
            try { previous.Dispose(); } catch (ObjectDisposedException) { }
        }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_layoutCts.Token);
        _searchDebounceCts = cts;
        _pendingSearchTask = RunDebouncedSearchAsync(cts.Token);
    }

    private async Task RunDebouncedSearchAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(110, token).ConfigureAwait(false);
            var dispatcher = _context?.Dispatcher;
            if (dispatcher is not null)
            {
                await dispatcher.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested && !_disposed)
                    {
                        RunSearch(resetPage: true);
                        RequestRender();
                    }
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _pluginContext?.Log.Warn($"图标搜索更新失败：{ex.GetType().Name}");
        }
    }

    private void RunSearch(bool resetPage, string? preferredQualifiedName = null)
    {
        if (_disposed || _catalog is null) return;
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
        if (resetPage) _pageIndex = 0;
        else _pageIndex = Math.Clamp(_pageIndex, 0, Math.Max(0, ComputeTotalPages() - 1));

        RenderCurrentPage(preferredQualifiedName);
    }

    private int ComputeTotalPages() =>
        _filteredIcons.Count == 0 ? 0 : (int)Math.Ceiling((double)_filteredIcons.Count / (_catalog?.PageSize ?? 120));

    private void RenderCurrentPage(string? preferredQualifiedName = null)
    {
        var previousSelected = _selectedItem?.Entry.QualifiedName;
        if (_selectedItem is not null) _selectedItem.IsSelected = false;

        var pageSize = _catalog?.PageSize ?? 120;
        var start = _filteredIcons.Count == 0 ? 0 : _pageIndex * pageSize;
        var count = Math.Max(0, Math.Min(pageSize, _filteredIcons.Count - start));
        var cards = new List<IconCardItem>(count);
        for (var i = 0; i < count; i++)
        {
            var entry = _filteredIcons[start + i];
            cards.Add(new IconCardItem(entry, _catalog?.IsFavorite(entry.QualifiedName) ?? false));
        }
        _pageItems = cards;

        var targetQualified = preferredQualifiedName ?? previousSelected;
        var targetIndex = 0;
        if (targetQualified is not null)
        {
            var found = _pageItems.FindIndex(item => string.Equals(item.Entry.QualifiedName, targetQualified, StringComparison.Ordinal));
            if (found >= 0) targetIndex = found;
        }

        if (_pageItems.Count > 0) ApplySelection(targetIndex, bringIntoView: false);
        else
        {
            _selectedItem = null;
        }
    }

    private void ApplySelection(int pageIndex, bool bringIntoView)
    {
        if (pageIndex < 0 || pageIndex >= _pageItems.Count) return;
        if (_selectedItem is not null && !ReferenceEquals(_selectedItem, _pageItems[pageIndex]))
            _selectedItem.IsSelected = false;
        _selectedItem = _pageItems[pageIndex];
        _selectedItem.IsSelected = true;
        if (bringIntoView) BringCardIntoView(pageIndex);
    }

    private void BringCardIntoView(int pageIndex)
    {
        var scroll = _gridScroll;
        if (scroll?.Element is null) return;
        const double rowPitch = 106.0; // card 100px + 2*3px cell padding
        var row = pageIndex / GridColumns;
        var top = row * rowPitch;
        var bottom = top + rowPitch;
        var viewportH = scroll.ViewportSize.Height > 0 ? scroll.ViewportSize.Height : scroll.Element.GetBoundingClientRect().Height;
        if (viewportH <= 0) return;
        if (top < scroll.Offset.Y) _ = scroll.ScrollTo(0, top);
        else if (bottom > scroll.Offset.Y + viewportH) _ = scroll.ScrollTo(0, Math.Max(0, bottom - viewportH));
    }

    private void MoveSelection(int delta)
    {
        if (_pageItems.Count == 0) return;
        var currentIndex = _selectedItem is null ? -1 : _pageItems.IndexOf(_selectedItem);
        var nextIndex = Math.Clamp((currentIndex < 0 ? 0 : currentIndex) + delta, 0, _pageItems.Count - 1);
        ApplySelection(nextIndex, bringIntoView: true);
        RequestRender();
    }

    private void ChangePage(int direction)
    {
        var totalPages = ComputeTotalPages();
        if (totalPages <= 0) return;
        var nextPage = Math.Clamp(_pageIndex + direction, 0, totalPages - 1);
        if (nextPage == _pageIndex) return;
        _pageIndex = nextPage;
        RunSearch(resetPage: false);
        _gridScroll?.JumpTo(0, 0);
        RequestRender();
    }

    // ---- Export & clipboard ----
    internal async Task CopySelectedAsync()
    {
        var entry = _selectedItem?.Entry;
        if (entry is null || _disposed) return;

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
                var clipboard = Root?.Platform.Clipboard ?? throw new InvalidOperationException(Strings.clipboard_unavailable.CurrentValue);
                var ok = await clipboard.SetTextAsync(payload).ConfigureAwait(true);
                if (!ok) throw new InvalidOperationException(Strings.clipboard_unavailable.CurrentValue);
            }

            if (_disposed) return;
            _catalog?.RecordExported(entry.QualifiedName);
            _statusText = string.Format(CultureInfo.CurrentCulture, Strings.copied_format.CurrentValue, formatShort);
            ShowStatusBriefly();
        }
        catch (Exception ex)
        {
            _pluginContext?.Log.Warn($"导出图标到剪贴板失败：{ex.GetType().Name}");
            if (_disposed) return;
            _statusText = Strings.copy_failed.CurrentValue;
            ShowStatusBriefly();
        }
        if (!_disposed && IsMounted) RequestRender();
    }

    private void ShowStatusBriefly()
    {
        var version = ++_statusVersion;
        var token = _layoutCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1800, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed || version != _statusVersion) return;
                void Clear()
                {
                    if (_disposed || version != _statusVersion) return;
                    _statusText = string.Empty;
                    RequestRender();
                }
                if (_context?.Dispatcher is { } d) d.Post(Clear);
                else Clear();
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    // ---- Event handlers ----
    private void OnSearchInput(InputEvent e) => ApplySearchText(e.Value ?? string.Empty);

    private void ApplySearchText(string text)
    {
        if (_disposed) return;
        _searchText = text;
        _query = text;
        ScheduleSearch();
        RequestRender();
    }

    private void OnSearchFocus(FocusEvent e) { _searchFocused = true; RequestRender(); }
    private void OnSearchBlur(FocusEvent e) { _searchFocused = false; RequestRender(); }

    private void OnClearClick(PointerEvent e)
    {
        _searchText = string.Empty;
        _query = string.Empty;
        RunSearch(resetPage: true);
        FocusSearchBoxCaretEnd();
        RequestRender();
    }

    internal void ApplyPackIndex(int index)
    {
        if (_disposed || index < 0 || index >= _packOptions.Count) return;
        _packIndex = index;
        _selectedPack = _packOptions[index].Value;
        ReloadVariantOptions(_selectedPack, null);
        RunSearch(resetPage: true);
    }

    private void OnPackSelected(int index)
    {
        ApplyPackIndex(index);
        RequestRender();
    }

    internal void SelectVariantForTest(int index) => OnVariantSelected(index);
    internal void SelectFieldForTest(int index) => OnFieldSelected(index);
    internal void SetModeForTest(IconGalleryMode mode) => ApplyModeSelection(mode);

    private void OnVariantSelected(int index)
    {
        if (_disposed || index < 0 || index >= _variantOptions.Count) return;
        _variantIndex = index;
        _selectedVariant = _variantOptions[index].Value;
        RunSearch(resetPage: true);
        RequestRender();
    }

    private void OnFieldSelected(int index)
    {
        if (_disposed || index < 0 || index >= _fieldOptions.Count) return;
        _fieldIndex = index;
        _searchField = _fieldOptions[index].Value switch
        {
            "name" => IconSearchField.Name,
            "tag" => IconSearchField.Tag,
            _ => IconSearchField.All,
        };
        RunSearch(resetPage: true);
        RequestRender();
    }

    private void OnPageSizeSelected(int index)
    {
        if (_disposed || index < 0 || index >= _pageSizeOptions.Count) return;
        _pageSizeIndex = index;
        if (int.TryParse(_pageSizeOptions[index].Value, out var size))
        {
            _catalog?.SetPageSize(size);
            _pageIndex = 0;
            RunSearch(resetPage: false);
        }
        RequestRender();
    }

    private void ApplyModeSelection(IconGalleryMode mode)
    {
        _mode = mode;
        RunSearch(resetPage: true);
        RequestRender();
    }

    private void OnAllClick(PointerEvent e) => ApplyModeSelection(IconGalleryMode.All);
    private void OnFavClick(PointerEvent e) => ApplyModeSelection(IconGalleryMode.Favorites);
    private void OnRecentClick(PointerEvent e) => ApplyModeSelection(IconGalleryMode.Recent);

    private void ApplyFormatSelection(IconExportFormat format, bool persist)
    {
        _exportFormat = format;
        if (persist) _catalog?.SetDefaultFormat(format);
        RequestRender();
    }

    private void OnFormatPathClick(PointerEvent e) => ApplyFormatSelection(IconExportFormat.Path, persist: true);
    private void OnFormatSvgClick(PointerEvent e) => ApplyFormatSelection(IconExportFormat.Svg, persist: true);
    internal void SetFormatForTest(IconExportFormat format) => ApplyFormatSelection(format, persist: true);

    private void OnResetClick(PointerEvent e) => ResetAllFilters();

    internal void ResetAllFilters()
    {
        if (_disposed) return;
        _searchText = string.Empty;
        _query = string.Empty;
        _selectedPack = null;
        _selectedVariant = null;
        _searchField = IconSearchField.All;
        _packIndex = 0;
        _fieldIndex = 0;
        ReloadVariantOptions(null, null);
        _mode = IconGalleryMode.All;
        RunSearch(resetPage: true);
        FocusSearchBoxCaretEnd();
        RequestRender();
    }

    private void OnPrevClick(PointerEvent e) => ChangePage(-1);
    private void OnNextClick(PointerEvent e) => ChangePage(1);

    private void SelectCard(IconCardItem item, bool bringIntoView)
    {
        if (_disposed) return;
        var idx = _pageItems.IndexOf(item);
        if (idx >= 0)
        {
            ApplySelection(idx, bringIntoView);
            RequestRender();
        }
    }

    private void DoubleClickCard(IconCardItem item)
    {
        if (_disposed) return;
        var idx = _pageItems.IndexOf(item);
        if (idx >= 0) ApplySelection(idx, bringIntoView: false);
        _ = CopySelectedAsync();
    }

    private void StarCardClicked(IconCardItem item, PointerEvent e)
    {
        e.StopPropagation();
        if (_disposed || _catalog is null) return;
        _catalog.ToggleFavorite(item.Entry.QualifiedName);
        item.IsFavorite = _catalog.IsFavorite(item.Entry.QualifiedName);
        if (_mode == IconGalleryMode.Favorites) RunSearch(resetPage: false, item.Entry.QualifiedName);
        RequestRender();
    }

    private void OnDetailStarClick(PointerEvent e)
    {
        e.StopPropagation();
        if (_disposed || _catalog is null || _selectedItem is null) return;
        _catalog.ToggleFavorite(_selectedItem.Entry.QualifiedName);
        _selectedItem.IsFavorite = _catalog.IsFavorite(_selectedItem.Entry.QualifiedName);
        if (_mode == IconGalleryMode.Favorites) RunSearch(resetPage: false);
        RequestRender();
    }

    private void SelectSwatch(ColorSwatchItem swatch)
    {
        _selectedSwatch = swatch;
        foreach (var item in _swatches) item.IsSelected = ReferenceEquals(item, swatch);
        _catalog?.SetPreviewColor(swatch.Hex);
        RequestRender();
    }

    internal void SelectSwatchIndexForTest(int index)
    {
        if (index >= 0 && index < _swatches.Count) SelectSwatch(_swatches[index]);
    }

    private void ClickTag(string tag)
    {
        _searchText = tag;
        _query = tag;
        RunSearch(resetPage: true);
        FocusSearchBoxCaretEnd();
        RequestRender();
    }

    private void OnPreviewEnter() { _dataPreviewHovered = true; RequestRender(); }
    private void OnPreviewLeave() { _dataPreviewHovered = false; RequestRender(); }
    internal void SetPreviewHoverForTest(bool hovered) { if (hovered) OnPreviewEnter(); else OnPreviewLeave(); }

    private void OnCopyClick(PointerEvent e)
    {
        e.StopPropagation();
        _ = CopySelectedAsync();
    }

    private void OnRootKeyDown(KeyEvent e)
    {
        if (_disposed || e.IsComposing) return;
        var fromInput = e.Target is InputElement;
        if (!fromInput && e.Target is Element { IsFocusable: true }) return;
        HandleKey(e.Key, e.Modifiers, fromInput, out var handled);
        if (handled)
        {
            e.PreventDefault();
            e.StopPropagation();
        }
    }

    internal bool HandleKey(string key, KeyModifiers modifiers, bool fromInput, out bool handled)
    {
        handled = false;
        if (_disposed) return false;
        switch (key)
        {
            case "ArrowDown":
                MoveSelection(GridColumns); handled = true; break;
            case "ArrowUp":
                MoveSelection(-GridColumns); handled = true; break;
            case "ArrowRight" when !fromInput:
                MoveSelection(1); handled = true; break;
            case "ArrowLeft" when !fromInput:
                MoveSelection(-1); handled = true; break;
            case "PageDown":
                ChangePage(1); handled = true; break;
            case "PageUp":
                ChangePage(-1); handled = true; break;
            case "Enter":
                _ = CopySelectedAsync(); handled = true; break;
        }
        return handled;
    }
}
