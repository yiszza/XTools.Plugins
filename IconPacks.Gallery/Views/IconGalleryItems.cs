using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using IconPacks.Tags;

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

internal sealed class IconCardItem : INotifyPropertyChanged
{
    private static readonly SolidColorBrush ActiveStar = new(Color.Parse("#F0A020"));
    private static readonly SolidColorBrush InactiveStar = new(Color.Parse("#6E888888"));

    private bool _isSelected;
    private bool _isFavorite;

    public IconCardItem(IconEntry entry, bool isFavorite)
    {
        Entry = entry;
        _isFavorite = isFavorite;
    }

    public IconEntry Entry { get; }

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

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StarBrush));
            }
        }
    }

    public IBrush StarBrush => IsFavorite ? ActiveStar : InactiveStar;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed record TagChipItem(string Tag)
{
    public string Display => "#" + Tag;
}

internal sealed class ColorSwatchItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public ColorSwatchItem(string hex)
    {
        Hex = hex;
        Brush = new SolidColorBrush(Color.Parse(hex));
    }

    public string Hex { get; }

    public IBrush Brush { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record FilterOption(string Label, string? Value)
{
    public override string ToString() => Label;
}