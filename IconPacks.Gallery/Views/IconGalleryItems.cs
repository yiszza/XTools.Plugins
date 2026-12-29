namespace IconPacks.Gallery.Views;

internal static class PackLabels
{
    public static string Format(string pack) => pack switch
    {
        "FontAwesome" => "Font Awesome",
        "MaterialCommunity" => "Material Community",
        "Hero" => "Heroicons",
        _ => pack,
    };
}

internal sealed class IconCardItem
{
    public IconCardItem(IconPacks.Tags.IconEntry entry, bool isFavorite)
    {
        Entry = entry;
        _isFavorite = isFavorite;
    }

    public IconPacks.Tags.IconEntry Entry { get; }

    public Services.IconPathInfo PathInfo => _pathInfo ??= Services.IconExportFormats.GetPathInfo(Entry);
    private Services.IconPathInfo? _pathInfo;

    public string Name => Entry.Name;

    public string PackText => PackLabels.Format(Entry.Pack);

    public string VariantText => Entry.Variant;

    public string ToolTipText
    {
        get
        {
            var tags = Entry.Tags.Count == 0 ? string.Empty : "\n" + string.Join(", ", Entry.Tags.Take(8));
            return Entry.QualifiedName + tags;
        }
    }

    public bool IsSelected { get; set; }

    public bool IsFavorite
    {
        get => _isFavorite;
        set => _isFavorite = value;
    }

    private bool _isFavorite;
}

internal sealed record TagChipItem(string Tag)
{
    public string Display => "#" + Tag;
}

internal sealed class ColorSwatchItem
{
    public ColorSwatchItem(string hex, int paletteIndex)
    {
        Hex = hex;
        PaletteIndex = paletteIndex;
    }

    public string Hex { get; }

    /// <summary>调色板序号 0..6；-1 表示持久化下来的自定义颜色。</summary>
    public int PaletteIndex { get; }

    public bool IsSelected { get; set; }
}

internal sealed record FilterOption(string Label, string? Value)
{
    public override string ToString() => Label;
}
