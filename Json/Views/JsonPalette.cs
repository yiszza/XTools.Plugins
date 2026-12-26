using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Json.Views;

/// <summary>
/// 与宿主一致的配色：优先读取宿主主题令牌（XF* / XTools*），在无头探针或缺失令牌时回退到
/// 与宿主浅色 / 深色主题相同的颜色。布局每次创建时取当前主题快照。
/// </summary>
internal sealed class JsonPalette
{
    public JsonPalette()
    {
        var app = Application.Current;
        var dark = app?.ActualThemeVariant == ThemeVariant.Dark;
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        Page = Resolve(app, "XFPageBrush", variant, dark, 0xFF202020, 0xFFF3F3F3);
        Card = Resolve(app, "XFCardBrush", variant, dark, 0xFF2B2B2B, 0xFFFBFBFB);
        CardBorder = Resolve(app, "XFCardBorderBrush", variant, dark, 0xFF373737, 0xFFE5E5E5);
        Divider = Resolve(app, "XFCardDividerBrush", variant, dark, 0xFF3A3A3A, 0xFFEBEBEB);
        Well = Resolve(app, "XFWellBrush", variant, dark, 0xFF333333, 0xFFF3F3F3);
        WellBorder = Resolve(app, "XFWellBorderBrush", variant, dark, 0xFF3D3D3D, 0xFFE8E8E8);
        SubtleFill = Resolve(app, "XFSubtleFillBrush", variant, dark, 0x14FFFFFF, 0x0D000000);
        PrimaryText = Resolve(app, "XToolsPrimaryTextBrush", variant, dark, 0xFFFFFFFF, 0xFF1A1A1A);
        SecondaryText = Resolve(app, "XFTextSecondaryBrush", variant, dark, 0xFFBDBDBD, 0xFF5F5F5F);
        TertiaryText = Resolve(app, "XFTextTertiaryBrush", variant, dark, 0xFF9A9A9A, 0xFF8A8A8A);
        Accent = Resolve(app, "XToolsAccentBrush", variant, dark, 0xFF4CC2FF, 0xFF0067C0);
        AccentSoft = Resolve(app, "XToolsAccentSoftBrush", variant, dark, 0xFF1B3444, 0xFFD6E8F7);
        AccentText = Resolve(app, "XToolsAccentTextBrush", variant, dark, 0xFF7FD5FF, 0xFF005A9C);
        Success = Resolve(app, "XToolsSuccessBrush", variant, dark, 0xFF6CCB5F, 0xFF0F7B0F);
        Warning = Resolve(app, "XToolsWarningBrush", variant, dark, 0xFFFCE100, 0xFF9D5D00);
        Error = Resolve(app, "XToolsDangerBrush", variant, dark, 0xFFFF99A4, 0xFFC42B1C);
    }

    public IBrush Page { get; }

    public IBrush Card { get; }

    public IBrush CardBorder { get; }

    public IBrush Divider { get; }

    public IBrush Well { get; }

    public IBrush WellBorder { get; }

    public IBrush SubtleFill { get; }

    public IBrush PrimaryText { get; }

    public IBrush SecondaryText { get; }

    public IBrush TertiaryText { get; }

    public IBrush Accent { get; }

    public IBrush AccentSoft { get; }

    public IBrush AccentText { get; }

    public IBrush Success { get; }

    public IBrush Warning { get; }

    public IBrush Error { get; }

    private static IBrush Resolve(
        Application? app,
        string key,
        ThemeVariant variant,
        bool dark,
        uint darkArgb,
        uint lightArgb)
    {
        if (app is not null
            && app.Resources.TryGetResource(key, variant, out var value)
            && value is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Color.FromUInt32(dark ? darkArgb : lightArgb));
    }
}
