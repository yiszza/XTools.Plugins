using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using Color.Services;

namespace Color.Views;

internal sealed record ColorInitialState(string InputText);

/// <summary>颜色转换面板 ILayout 适配器；界面由 ColorPanelView.awaui 构建。</summary>
internal sealed class ColorLayout : PluginLayout
{
    internal const string FallbackHex = "#0099FF";
    private static readonly string[] CommandKeywords =
    [
        "color", "palette", "convert", "hex", "rgb", "调色板", "颜色转换", "色值",
    ];

    private readonly ColorPanelView _view;

    internal ColorLayout(ILayoutContext context, IPluginContext plugin, ColorStore store, ColorInitialState initial)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plugin);
        _view = new ColorPanelView(context, plugin.Log, store, initial);
        _view.RefreshRequested = RaiseInvalidated;
    }

    protected override Node RenderNodes() => _view.RenderNodes();

    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }

    internal ColorPanelView View => _view;

    internal static bool TryStripCommandPrefix(string? text, out string remainder)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        foreach (var keyword in CommandKeywords)
        {
            if (trimmed.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
                && (trimmed.Length == keyword.Length || char.IsWhiteSpace(trimmed[keyword.Length])))
            {
                remainder = trimmed[keyword.Length..].Trim();
                return true;
            }
        }
        remainder = trimmed;
        return false;
    }

    internal static ColorInitialState ParseInitialInput(string? text, IReadOnlyList<string> recent)
    {
        TryStripCommandPrefix(text, out var candidate);
        if (candidate.Length == 0)
        {
            return new ColorInitialState(recent.Count > 0 ? recent[0] : FallbackHex);
        }
        return new ColorInitialState(candidate);
    }
}
