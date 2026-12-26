using System.Text.Json;
using IconPacks.Tags;
using XTools.Contracts;

namespace IconPacks.Gallery.Services;

/// <summary>
/// IconPacks.Tags 目录与搜索封装：直接使用 IconPacksTags 的名称/标签匹配、评分排序与多词 AND 语义，
/// 并通过 IPluginContext.Storage 持久化收藏、最近导出、默认导出格式、每页数量与预览颜色。
/// </summary>
internal sealed class IconCatalogService
{
    internal const int MaxFavorites = 1000;
    internal const int MaxRecents = 100;
    internal static readonly int[] SupportedPageSizes = { 120, 240, 360 };

    private const string FavoritesKey = "favorites.v1";
    private const string RecentsKey = "recents.v1";
    private const string DefaultFormatKey = "default_export_format";
    private const string PageSizeKey = "page_size";
    private const string PreviewColorKey = "preview_color";

    private readonly IPluginStorage _storage;
    private readonly IPluginLogger _log;
    private readonly IconTagCatalog _catalog;
    private readonly Dictionary<string, IconEntry> _byQualifiedName;
    private readonly Dictionary<string, IReadOnlyList<string>> _variantsCache = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _favorites = new();
    private HashSet<string> _favoriteSet = new(StringComparer.Ordinal);
    private List<string> _recents = new();
    private Dictionary<string, int> _recentRanks = new(StringComparer.Ordinal);

    public IconCatalogService(IPluginContext context, IconTagCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        _storage = context.Storage;
        _log = context.Log;
        _catalog = catalog ?? IconPacksTags.Catalog;

        _byQualifiedName = new Dictionary<string, IconEntry>(_catalog.Icons.Count, StringComparer.Ordinal);
        foreach (var icon in _catalog.Icons)
        {
            _byQualifiedName[icon.QualifiedName] = icon;
        }

        _favorites = LoadStringList(FavoritesKey, MaxFavorites);
        _favoriteSet = new HashSet<string>(_favorites, StringComparer.Ordinal);
        _recents = LoadStringList(RecentsKey, MaxRecents);
        RebuildRecentRanks();

        DefaultFormat = IconExportFormats.ParseFormatId(_storage.Get(DefaultFormatKey));
        var pageSize = ReadInt(PageSizeKey, 120);
        PageSize = SupportedPageSizes.Contains(pageSize) ? pageSize : 120;
        PreviewColorHex = IconExportFormats.NormalizeHexColor(_storage.Get(PreviewColorKey) ?? "#0067C0");
    }

    public IReadOnlyList<string> Packs => _catalog.Packs;

    public int TotalCount => _catalog.Icons.Count;

    public IconExportFormat DefaultFormat { get; private set; }

    public int PageSize { get; private set; }

    public string PreviewColorHex { get; private set; }

    public IReadOnlyList<string> Favorites => _favorites;

    public IReadOnlyList<string> Recents => _recents;

    public IReadOnlySet<string> FavoriteSet => _favoriteSet;

    public bool IsFavorite(string qualifiedName) => _favoriteSet.Contains(qualifiedName);

    public bool TryGetIcon(string qualifiedName, out IconEntry icon) =>
        _byQualifiedName.TryGetValue(qualifiedName, out icon!);

    public IReadOnlyList<string> GetVariants(string? pack)
    {
        var cacheKey = pack ?? string.Empty;
        if (_variantsCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var variants = string.IsNullOrEmpty(pack)
            ? _catalog.Icons.Select(icon => icon.Variant)
            : _catalog.Icons.Where(icon => string.Equals(icon.Pack, pack, StringComparison.OrdinalIgnoreCase))
                .Select(icon => icon.Variant);

        var list = variants
            .Distinct(StringComparer.Ordinal)
            .OrderBy(variant => variant, StringComparer.Ordinal)
            .ToArray();
        _variantsCache[cacheKey] = list;
        return list;
    }

    /// <summary>调用 IconPacks.Tags 搜索并按可选的限定集合（收藏或最近）过滤。</summary>
    public IReadOnlyList<IconEntry> Search(
        string? query,
        string? pack,
        string? variant,
        IconSearchField fields,
        ISet<string>? restrictToQualifiedNames = null,
        bool orderByRecents = false)
    {
        var results = IconPacksTags.Search(
            query,
            new IconSearchOptions
            {
                Fields = fields == 0 ? IconSearchField.All : fields,
                Pack = pack,
                Variant = variant,
                Limit = 0,
            });

        IEnumerable<IconEntry> entries = results.Select(static result => result.Icon);
        if (restrictToQualifiedNames is not null)
        {
            entries = entries.Where(icon => restrictToQualifiedNames.Contains(icon.QualifiedName));
        }

        if (orderByRecents && restrictToQualifiedNames is not null)
        {
            entries = entries
                .Select(icon => (_recentRanks.TryGetValue(icon.QualifiedName, out var rank) ? rank : int.MaxValue, Icon: icon))
                .OrderBy(static pair => pair.Item1)
                .Select(static pair => pair.Icon);
        }

        return entries.ToArray();
    }

    public bool ToggleFavorite(string qualifiedName)
    {
        if (!_byQualifiedName.ContainsKey(qualifiedName))
        {
            return false;
        }

        bool added;
        if (_favoriteSet.Remove(qualifiedName))
        {
            _favorites.Remove(qualifiedName);
            added = false;
        }
        else
        {
            _favorites.Insert(0, qualifiedName);
            if (_favorites.Count > MaxFavorites)
            {
                for (var i = _favorites.Count - 1; i >= MaxFavorites; i--)
                {
                    _favoriteSet.Remove(_favorites[i]);
                    _favorites.RemoveAt(i);
                }
            }

            _favoriteSet.Add(qualifiedName);
            added = true;
        }

        SaveStringList(FavoritesKey, _favorites);
        return added;
    }

    public void RecordExported(string qualifiedName)
    {
        if (!_byQualifiedName.ContainsKey(qualifiedName))
        {
            return;
        }

        _recents.Remove(qualifiedName);
        _recents.Insert(0, qualifiedName);
        if (_recents.Count > MaxRecents)
        {
            _recents.RemoveRange(MaxRecents, _recents.Count - MaxRecents);
        }

        RebuildRecentRanks();
        SaveStringList(RecentsKey, _recents);
    }

    public void SetDefaultFormat(IconExportFormat format)
    {
        DefaultFormat = format;
        TryWrite(() => _storage.Set(DefaultFormatKey, IconExportFormats.FormatId(format)));
    }

    public void SetPageSize(int pageSize)
    {
        if (!SupportedPageSizes.Contains(pageSize))
        {
            return;
        }

        PageSize = pageSize;
        TryWrite(() => _storage.Set(PageSizeKey, pageSize.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    public void SetPreviewColor(string colorHex)
    {
        PreviewColorHex = IconExportFormats.NormalizeHexColor(colorHex);
        TryWrite(() => _storage.Set(PreviewColorKey, PreviewColorHex));
    }

    private void RebuildRecentRanks()
    {
        _recentRanks = new Dictionary<string, int>(_recents.Count, StringComparer.Ordinal);
        for (var i = 0; i < _recents.Count; i++)
        {
            _recentRanks[_recents[i]] = i;
        }
    }

    private List<string> LoadStringList(string key, int maxCount)
    {
        try
        {
            var json = _storage.Get(key);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<string>();
            }

            var values = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            return values
                .Where(value => !string.IsNullOrWhiteSpace(value) && _byQualifiedName.ContainsKey(value))
                .Distinct(StringComparer.Ordinal)
                .Take(maxCount)
                .ToList();
        }
        catch (Exception ex)
        {
            _log.Warn($"读取 IconPacks.Gallery 存储失败（{key}）：{ex.GetType().Name}");
            return new List<string>();
        }
    }

    private int ReadInt(string key, int fallback)
    {
        try
        {
            var raw = _storage.Get(key);
            return int.TryParse(raw, out var value) ? value : fallback;
        }
        catch (Exception ex)
        {
            _log.Warn($"读取 IconPacks.Gallery 数值设置失败（{key}）：{ex.GetType().Name}");
            return fallback;
        }
    }

    private void SaveStringList(string key, List<string> values)
    {
        TryWrite(() => _storage.Set(key, JsonSerializer.Serialize(values)));
    }

    private void TryWrite(Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex)
        {
            _log.Warn($"保存 IconPacks.Gallery 设置失败：{ex.GetType().Name}");
        }
    }
}