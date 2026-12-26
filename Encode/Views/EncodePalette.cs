using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Encode.Views;

/// <summary>
/// 编码转换面板的主题配色：优先读取宿主主题令牌（XF* / XTools*），缺失时回退到与宿主一致的浅 / 深内置配色。
/// Theme palette for the encoding panel: reads host theme tokens (XF* / XTools*) first and falls back to the
/// built-in light/dark palette matching the host.
/// </summary>
internal sealed class EncodePalette
{
    public const string DefaultUiFont = "Segoe UI Variable Text, Segoe UI";
    public const string MonoFont = "Cascadia Mono, Consolas, Courier New";

    public EncodePalette(bool? forceDark = null)
    {
        var app = Application.Current;
        var dark = forceDark ?? app?.ActualThemeVariant == ThemeVariant.Dark;
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        Page = Resolve(app, "XFPageBrush", variant, dark, 0xFF202020, 0xFFF3F3F3);
        Card = Resolve(app, "XFCardBrush", variant, dark, 0xFF2B2B2B, 0xFFFBFBFB);
        CardBorder = Resolve(app, "XFCardBorderBrush", variant, dark, 0xFF373737, 0xFFE5E5E5);
        Divider = Resolve(app, "XFCardDividerBrush", variant, dark, 0xFF3A3A3A, 0xFFEBEBEB);
        Well = Resolve(app, "XFWellBrush", variant, dark, 0xFF333333, 0xFFF3F3F3);
        WellBorder = Resolve(app, "XFWellBorderBrush", variant, dark, 0xFF3D3D3D, 0xFFE8E8E8);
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
