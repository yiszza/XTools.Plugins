using XTools.Contracts;
using IconPacks.Gallery.Services;
using IconPacks.Gallery.Views;
using IconPacks.Gallery.Localization;

namespace IconPacks.Gallery;

/// <summary>
/// IconPacks.Gallery 插件入口：提供「IconPacks.Gallery」（gallery）与「convertShapetoPath」（convert-shape-to-path）界面命令。
/// 画廊支持搜索与 SVG/Path 导出。转换命令使用 svg_union 将启动器传入的 SVG 文件转换为单条 PathData。
/// </summary>
public sealed class IconGalleryPlugin : IPlugin
{
    private IPluginContext? _context;
    private Lazy<IconCatalogService>? _catalogService;
    private SvgUnionConverter? _svgUnionConverter;
    private int _disposed;

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        _context = context;
        PluginStyles.EnsureRegistered();
        // 启动器注册命令、匹配输入和单独使用 SVG 转换时都不需要加载图标目录。
        _catalogService = new Lazy<IconCatalogService>(() => new IconCatalogService(context));
        _svgUnionConverter = new SvgUnionConverter(context.PluginDirectory);
        context.Log.Info(Strings.plugin_initialized.CurrentValue);
        return Task.CompletedTask;
    }

    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var context = _context ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);
        var catalog = _catalogService ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);
        var converter = _svgUnionConverter ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);

        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["gallery"] = new GalleryHandler(context, catalog),
            ["convert-shape-to-path"] = new ConvertShapeToPathHandler(context, converter),
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var converter = Interlocked.Exchange(ref _svgUnionConverter, null);
        _catalogService = null;
        _context = null;
        if (converter is not null)
        {
            // 原生库释放最多等待正在执行的转换退出，放到线程池避免卡住 UI 线程。
            await Task.Run(converter.Dispose).ConfigureAwait(false);
        }
    }

    internal sealed class ConvertShapeToPathHandler : IUiCommandHandler, IInputMatcher
    {
        private readonly IPluginContext _pluginContext;
        private readonly SvgUnionConverter _converter;

        public ConvertShapeToPathHandler(IPluginContext pluginContext, SvgUnionConverter converter)
        {
            _pluginContext = pluginContext ?? throw new ArgumentNullException(nameof(pluginContext));
            _converter = converter ?? throw new ArgumentNullException(nameof(converter));
        }

        private static readonly string[] TextTriggers =
        {
            "convertshapetopath", "convert-shape-to-path", "svg to path", "convert svg", "svg2path",
            "转换svg", "svg转路径", "svg转path", "路径转换",
        };

        public bool CanMatch(LauncherInput input)
        {
            if (input is null)
            {
                return false;
            }

            if (input.Items.Count > 0)
            {
                return FindFirstSvgPath(input) is not null;
            }

            var text = input.Text.Trim();
            if (text.Length == 0)
            {
                return false;
            }

            foreach (var trigger in TextTriggers)
            {
                if (text.StartsWith(trigger, StringComparison.OrdinalIgnoreCase)
                    && (text.Length == trigger.Length || char.IsWhiteSpace(text[trigger.Length])))
                {
                    return true;
                }
            }

            return false;
        }

        public ILayout? CreateLayout(ILayoutContext context, LauncherInput input)
        {
            ArgumentNullException.ThrowIfNull(context);
            var svgPath = FindFirstSvgPath(input);
            return new ConvertShapeToPathLayout(context, _pluginContext, _converter, svgPath);
        }

        internal static string? FindFirstSvgPath(LauncherInput? input)
        {
            if (input is null || input.Items.Count == 0)
            {
                return null;
            }

            foreach (var item in input.Items)
            {
                try
                {
                    if (item is FileItem { IsDirectory: false } file
                        && SvgUnionConverter.IsSvgFile(file.Path)
                        && File.Exists(file.Path))
                    {
                        return Path.GetFullPath(file.Path);
                    }
                }
                catch (Exception)
                {
                    // 非法路径不阻断其它候选输入项。
                }
            }

            return null;
        }
    }

    internal sealed class GalleryHandler : IUiCommandHandler, IInputMatcher
    {
        private static readonly string[] CommandPrefixes = { "iconpacks", "icons", "gallery", "icon", "图标库", "图标", "svg" };

        private readonly IPluginContext _pluginContext;
        private readonly Lazy<IconCatalogService> _catalog;

        public GalleryHandler(IPluginContext pluginContext, Lazy<IconCatalogService> catalog)
        {
            _pluginContext = pluginContext;
            _catalog = catalog;
        }

        public bool CanMatch(LauncherInput input)
        {
            if (input is null || !input.IsTextOnly)
            {
                return false;
            }

            var text = input.Text.TrimStart();
            return StartsWithCommandPrefix(text, out _);
        }

        public ILayout? CreateLayout(ILayoutContext context, LauncherInput input)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (input is null || !input.IsTextOnly)
            {
                return null;
            }

            var initialQuery = ExtractInitialQuery(input.Text);
            return new IconGalleryLayout(context, _pluginContext, _catalog.Value, initialQuery);
        }

        internal static string ExtractInitialQuery(string? text)
        {
            var trimmed = (text ?? string.Empty).TrimStart();
            return StartsWithCommandPrefix(trimmed, out var prefixLength)
                ? trimmed[prefixLength..].Trim()
                : string.Empty;
        }

        private static bool StartsWithCommandPrefix(string text, out int consumed)
        {
            foreach (var prefix in CommandPrefixes)
            {
                if (text.Length < prefix.Length || !text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (text.Length == prefix.Length || char.IsWhiteSpace(text[prefix.Length]))
                {
                    consumed = prefix.Length;
                    return true;
                }
            }

            consumed = 0;
            return false;
        }
    }
}
