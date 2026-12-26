using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Screenshot.Views;

/// <summary>
/// 文字识别面板与结果窗口共用的一套主题配色：优先读取宿主主题令牌（XF* / XTools*），
/// 在独立窗口或探针环境缺失时回退到与宿主一致的内置浅 / 深配色。
/// Shared theme palette for the OCR panel and result window: host theme tokens (XF* / XTools*) first,
/// falling back to the built-in light/dark palette matching the host when tokens are unavailable.
/// </summary>
internal sealed class OcrPalette
{
    private const string DefaultSymbolFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    public const string DefaultUiFont = "Segoe UI Variable Text, Segoe UI";

    public OcrPalette(bool? forceDark = null)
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
        SwitchOff = Resolve(app, "XFSwitchOffBrush", variant, dark, 0xFF9A9A9A, 0xFF5F5F5F);
        SwitchThumbOff = Resolve(app, "XFSwitchThumbOffBrush", variant, dark, 0xFF9A9A9A, 0xFF5F5F5F);
        SymbolFont = ResolveFont(app, variant);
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

    public IBrush SwitchOff { get; }

    public IBrush SwitchThumbOff { get; }

    public FontFamily SymbolFont { get; }

    private static IBrush Resolve(Application? app, string key, ThemeVariant variant, bool dark, uint darkArgb, uint lightArgb)
    {
        if (app is not null
            && app.Resources.TryGetResource(key, variant, out var value)
            && value is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Color.FromUInt32(dark ? darkArgb : lightArgb));
    }

    private static FontFamily ResolveFont(Application? app, ThemeVariant variant)
    {
        if (app is not null
            && app.Resources.TryGetResource("SymbolThemeFontFamily", variant, out var value)
            && value is FontFamily family)
        {
            return family;
        }

        return new FontFamily(DefaultSymbolFont);
    }
}
