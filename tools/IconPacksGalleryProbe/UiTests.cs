using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using AwAUI.Platform;
using AwAUI.UI;
using Echoes;
using IconPacks.Gallery;
using IconPacks.Gallery.Localization;
using IconPacks.Gallery.Services;
using IconPacks.Gallery.Views;
using IconPacks.Tags;
using XTools.Contracts;

namespace IconPacksGalleryProbe;

internal static class UiTests
{
    public static int RunAllTests(string stagedDir)
    {
        var runner = new TestRunner();
        try
        {
            Program.RunNonUiTests(runner, stagedDir);
            RunGalleryTests(runner, stagedDir);
            RunConvertShapeToPathTests(runner, stagedDir);
            RunCrossContextAwAuiLifecycleTest(runner, stagedDir);
        }
        catch (Exception ex)
        {
            Console.WriteLine("测试运行异常：" + ex);
            runner.Check("测试套件无未捕获异常", false, ex.ToString());
        }
        finally
        {
            TranslationProvider.SetCulture(CultureInfo.GetCultureInfo("zh-CN"));
        }

        runner.Summary();
        return runner.Failed == 0 ? 0 : 1;
    }

    private static PumpDispatcher NewPump() => new();

    private static void PumpDelay(HeadlessGalleryHost host, int ms)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end)
        {
            host.PumpFrames();
            Thread.Sleep(10);
        }
        host.PumpFrames();
    }

    private static IconGalleryPlugin CreateGalleryPlugin(ProbePluginContext ctx)
    {
        var plugin = new IconGalleryPlugin();
        plugin.InitializeAsync(ctx, CancellationToken.None).GetAwaiter().GetResult();
        return plugin;
    }

    private static void RunGalleryTests(TestRunner runner, string stagedDir)
    {
        Console.WriteLine("\n== IconPacks.Gallery AwAUI 画廊 UI 与真实 DOM 交互测试 ==");
        var pump = NewPump();
        var sharedStore = new Dictionary<string, string>(StringComparer.Ordinal);
        var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-uitest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        var pluginContext = new ProbePluginContext(stagedDir, dataDir, new ProbeStorage(sharedStore), pump);
        var plugin = CreateGalleryPlugin(pluginContext);
        var handlers = plugin.GetHandlers();

        try
        {
            runner.Check("GetHandlers 返回 gallery 与 convert-shape-to-path 两个 UI 处理器",
                handlers.Count == 2 && handlers["gallery"] is IUiCommandHandler && handlers["convert-shape-to-path"] is IUiCommandHandler);

            var galleryHandler = (IUiCommandHandler)handlers["gallery"];
            var galleryMatcher = (IInputMatcher)handlers["gallery"];
            runner.Check("画廊匹配 icon / icons / iconpacks / 图标 前缀并匹配文本",
                galleryMatcher.CanMatch(LauncherInput.FromText("icon arrow"))
                && galleryMatcher.CanMatch(LauncherInput.FromText("icons home"))
                && galleryMatcher.CanMatch(LauncherInput.FromText("图标库 房子"))
                && galleryMatcher.CanMatch(LauncherInput.FromText("iconpacks rocket"))
                && !galleryMatcher.CanMatch(LauncherInput.FromText("chrome browser"))
                && !galleryMatcher.CanMatch(LauncherInput.FromFiles(string.Empty, new[] { new FileItem("a.png", false) })));

            var ctx = new ProbeLayoutContext(pluginContext, "gallery");
            var layout = (IconGalleryLayout)galleryHandler.CreateLayout(ctx, LauncherInput.FromText("icon home"))!;
            using (var host = new HeadlessGalleryHost(938, 620, dark: false, pump))
            {
                host.MountLayout(layout);
                PumpDelay(host, 260);

                runner.Check("布局返回非空 AwAUI 节点根与空宿主占位符",
                    layout.Root is AwAUI.UI.Node && layout.Root is not Component && layout.BuildNode() is AwAUI.UI.Div && layout.SearchBoxPlaceholder is null);
                runner.Check("画廊初始关键词 home 生效且首页 120 项",
                    layout.SearchText == "home" && layout.FilteredCount > 0 && layout.PageItems.Count == 120 && layout.TotalPages > 1,
                    $"q={layout.SearchText}, count={layout.PageItems.Count}");
                var cards = host.MountedByClass("ipg-card");
                runner.Check("挂载 DOM 渲染 120 张卡片节点", cards.Count == 120, $"domCards={cards.Count}");
                if (cards.Count >= 6)
                {
                    var r = cards.Take(6).Select(c => c.GetBoundingClientRect()).ToArray();
                    runner.Check("图标网格固定五列，第六张卡片在下一行首列",
                        r.Take(5).All(p => Math.Abs(p.Y - r[0].Y) < 1)
                        && r[5].Y > r[0].Y + 50
                        && Math.Abs(r[5].X - r[0].X) < 1,
                        $"y0={r[0].Y:0.#}, y5={r[5].Y:0.#}, x0={r[0].X:0.#}, x5={r[5].X:0.#}");
                }

                var (rootW, rootH) = layout.View.RootSizeForTest();
                runner.Check("画廊根组件尺寸与设计画布一致（938x620）",
                    Math.Abs(rootW - 938) < 2 && Math.Abs(rootH - 620) < 2, $"w={rootW:0.#}, h={rootH:0.#}");
                runner.Check("初始选中第一张卡片且预览 SVG 文档生成",
                    layout.SelectedCard is not null && ReferenceEquals(layout.SelectedCard, layout.PageItems[0])
                    && layout.View.PreviewDoc is not null);
                runner.Check("初始默认 Path 格式选中且 SVG 未选中", layout.FormatPathActive && !layout.FormatSvgActive);

                var fmtButtons = host.MountedByClass("ipg-fmt");
                runner.Check("找到 Path / SVG 格式按钮", fmtButtons.Count == 2);
                if (fmtButtons.Count == 2)
                {
                    host.Host.Root.Input.DispatchClick(fmtButtons[1]);
                    PumpDelay(host, 60);
                    runner.Check("DOM 点击 SVG 分段按钮后切换为 SVG 导出并持久化",
                        layout.FormatSvgActive && !layout.FormatPathActive && layout.Catalog.DefaultFormat == IconExportFormat.Svg);
                }

                var pagerBtns = host.MountedByClass("ipg-pager-btn");
                runner.Check("分页按钮存在", pagerBtns.Count == 2);
                if (pagerBtns.Count == 2)
                {
                    runner.Check("首页禁用上一页，可前往下一页", pagerBtns[0].IsDisabled && !pagerBtns[1].IsDisabled);
                    host.Host.Root.Input.DispatchClick(pagerBtns[1]);
                    PumpDelay(host, 60);
                    runner.Check("DOM 点击下一页后 PageIndex=1 且选中项有效", layout.PageIndex == 1 && layout.SelectedCard is not null);
                    host.Host.Root.Input.DispatchClick(pagerBtns[0]);
                    PumpDelay(host, 60);
                    runner.Check("DOM 点击上一页后回到 PageIndex=0", layout.PageIndex == 0);
                }

                cards = host.MountedByClass("ipg-card");
                host.Host.Root.Input.DispatchClick(cards[2]);
                PumpDelay(host, 60);
                runner.Check("DOM 点击第 3 张卡片后选中该卡片并更新右侧详情",
                    ReferenceEquals(layout.SelectedCard, layout.PageItems[2]) && layout.View.DetailName == layout.PageItems[2].Name);

                var selectedBeforeStar = layout.SelectedCard;
                var firstCardItem = layout.PageItems[0];
                var favBefore = layout.Catalog.IsFavorite(firstCardItem.Entry.QualifiedName);
                var starBtns = host.MountedByClass("ipg-card-star");
                host.Host.Root.Input.DispatchClick(starBtns[0]);
                PumpDelay(host, 60);
                runner.Check("点击卡片星标只切换收藏且不改变当前选中项",
                    layout.Catalog.IsFavorite(firstCardItem.Entry.QualifiedName) == !favBefore
                    && ReferenceEquals(layout.SelectedCard, selectedBeforeStar));

                var selEntry = layout.SelectedCard!.Entry;
                var detailStars = host.MountedByClass("ipg-detail-star");
                host.Host.Root.Input.DispatchClick(detailStars[0]);
                PumpDelay(host, 60);
                runner.Check("预览区星标收藏写入存储并更新星标状态",
                    layout.Catalog.IsFavorite(selEntry.QualifiedName) && layout.View.IsSelectedFavorite);

                var segs = host.MountedByClass("ipg-seg");
                host.Host.Root.Input.DispatchClick(segs[1]);
                PumpDelay(host, 60);
                runner.Check("收藏分段模式下当前页全部为已收藏图标",
                    layout.FavoritesModeActive && layout.PageItems.Count > 0 && layout.PageItems.All(i => i.IsFavorite));

                string? copied = null;
                layout.View.WriteClipboardOverride = s => { copied = s; return Task.CompletedTask; };
                layout.View.DispatchKeyForTest("Enter", KeyModifiers.None, fromInput: true);
                PumpDelay(host, 80);

                host.Host.Root.Input.DispatchClick(segs[2]);
                PumpDelay(host, 60);
                runner.Check("最近分段模式包含刚复制的图标",
                    layout.RecentModeActive && layout.PageItems.Any(i => i.Entry.QualifiedName == selEntry.QualifiedName));
                host.Host.Root.Input.DispatchClick(segs[0]);
                PumpDelay(host, 60);
                runner.Check("切回全部模式后退出收藏/最近筛选", !layout.FavoritesModeActive && !layout.RecentModeActive);

                var swatches = host.MountedByClass("ipg-swatch");
                runner.Check("渲染至少 7 个色板按钮", swatches.Count >= 7, $"swatches={swatches.Count}");
                host.Host.Root.Input.DispatchClick(swatches[3]); // #D13438 red
                PumpDelay(host, 60);
                layout.View.SetFormatForTest(IconExportFormat.Svg);
                runner.Check("点击红色色板后 SVG 预览填充色同步更新并持久化",
                    layout.View.SelectedSwatchHex.Equals("#D13438", StringComparison.OrdinalIgnoreCase)
                    && layout.View.FullExportText.Contains("fill=\"#D13438\"", StringComparison.OrdinalIgnoreCase)
                    && layout.Catalog.PreviewColorHex.Equals("#D13438", StringComparison.OrdinalIgnoreCase));

                var tagPills = host.MountedByClass("ipg-tag-pill");
                if (tagPills.Count == 0)
                {
                    layout.View.SetSearchTextForTest("home");
                    host.PumpUntil(layout.PendingSearchTask);
                    tagPills = host.MountedByClass("ipg-tag-pill");
                }
                runner.Check("右侧详情显示标签胶囊按钮", tagPills.Count > 0);
                if (tagPills.Count > 0)
                {
                    var expectedTag = layout.View.CurrentTags[0].Tag;
                    host.Host.Root.Input.DispatchClick(tagPills[0]);
                    host.PumpUntil(layout.PendingSearchTask);
                    runner.Check("点击标签胶囊按该标签搜索",
                        layout.SearchText == expectedTag && layout.FilteredCount > 0, $"q={layout.SearchText}");
                }

                // 真实键盘文本输入：先点清除按钮再向 InputElement 派发文本
                layout.ResetAllFilters();
                host.PumpFrames();
                var searchInputs = host.MountedByClass("ipg-search-input");
                runner.Check("内部搜索框 Input 节点已挂载", searchInputs.Count >= 1);
                if (searchInputs.Count > 0 && searchInputs[0] is InputElement inputEl)
                {
                    inputEl.Focus();
                    host.PumpFrames();
                    host.Host.Root.Input.DispatchTextInput("rocket");
                    host.PumpUntil(layout.PendingSearchTask);
                    runner.Check("通过 InputManager 真实输入文本触发防抖搜索",
                        layout.SearchText == "rocket" && layout.FilteredCount > 0 && layout.FilteredCount < 200,
                        $"q={layout.SearchText}, n={layout.FilteredCount}");
                    // 布局打开时按 Backspace 在插件输入框内不应触发宿主关闭（由宿主 LauncherView 处理，此处确认布局保留输入文本）
                    runner.Check("输入搜索文本后布局保持打开且未请求宿主关闭", ctx.ClosedWith is null && !string.IsNullOrEmpty(inputEl.Value));
                }

                layout.ResetAllFilters();
                host.PumpFrames();
                var materialIdx = layout.View.PackOptions.FindIndex(o => o.Value == "Material");
                layout.View.ApplyPackIndex(materialIdx);
                PumpDelay(host, 40);
                runner.Check("Material 包筛选后 Variant 下拉包含 5 种样式（+全部）",
                    layout.View.VariantOptions.Count == 6 && layout.PageItems.All(i => i.Entry.Pack == "Material"));

                var lucideIdx = layout.View.PackOptions.FindIndex(o => o.Value == "Lucide");
                layout.View.ApplyPackIndex(lucideIdx);
                PumpDelay(host, 40);
                runner.Check("Lucide 筛选下所有当前页图标均来自 Lucide", layout.PageItems.All(i => i.Entry.Pack == "Lucide"));
                var regIdx = layout.View.VariantOptions.FindIndex(o => o.Value == "Regular");
                if (regIdx < 0) regIdx = 1;
                layout.View.SelectVariantForTest(regIdx);
                layout.View.SelectFieldForTest(2);
                PumpDelay(host, 40);
                runner.Check("选择样式与标签范围后筛选状态一致",
                    layout.PageItems.All(i => i.Entry.Pack == "Lucide") || layout.EmptyVisible);

                layout.ResetAllFilters();
                layout.View.SetSearchTextForTest("zzzznonexistenticonquery");
                host.PumpUntil(layout.PendingSearchTask);
                runner.Check("无结果时显示空状态、禁用复制且预览文档为空",
                    layout.EmptyVisible && layout.View.FullExportText.Length == 0 && layout.View.PreviewDoc is null
                    && layout.View.EmptyTitle.Length > 0 && layout.View.EmptyHint.Length > 0);
                layout.ResetAllFilters();
                host.PumpFrames();
                runner.Check("重置后恢复全部图标且空状态消失",
                    layout.FilteredCount > 37000 && !layout.EmptyVisible && layout.SearchText.Length == 0 && layout.View.PackIndex == 0);

                var beforeSelected = layout.SelectedCard!;
                layout.View.DispatchKeyForTest("ArrowDown", KeyModifiers.None, fromInput: true);
                var afterIndex = layout.PageItems.ToList().IndexOf(layout.SelectedCard!);
                var beforeIndex = layout.PageItems.ToList().IndexOf(beforeSelected);
                runner.Check("按 Down 键移到下一行同一列 (+5)", afterIndex == beforeIndex + 5, $"{beforeIndex} -> {afterIndex}");

                var selBeforeLeft = layout.SelectedCard;
                var leftBool = layout.View.DispatchKeyForTest("ArrowLeft", KeyModifiers.None, fromInput: true);
                runner.Check("焦点在输入框时 Left 键不拦截，保留光标移动", !leftBool && ReferenceEquals(layout.SelectedCard, selBeforeLeft));

                layout.View.DispatchKeyForTest("PageDown", KeyModifiers.None, fromInput: true);
                runner.Check("PageDown 翻到第 2 页", layout.PageIndex == 1, $"PageIndex={layout.PageIndex}");
                layout.View.DispatchKeyForTest("PageUp", KeyModifiers.None, fromInput: true);
                runner.Check("PageUp 返回第 1 页", layout.PageIndex == 0);

                layout.View.SetFormatForTest(IconExportFormat.Svg);
                copied = null;
                layout.View.DispatchKeyForTest("Enter", KeyModifiers.None, fromInput: true);
                PumpDelay(host, 80);
                runner.Check("Enter 按 SVG 导出复制且不关闭布局",
                    copied is { Length: > 0 } s && s.StartsWith("<svg", StringComparison.Ordinal)
                    && ctx.ClosedWith is null && layout.View.StatusTextValue.Length > 0);
                runner.Check("数据预览与 SVG 导出格式一致",
                    layout.View.DataPreviewText.Length > 0 && copied!.StartsWith(layout.View.DataPreviewText, StringComparison.Ordinal));

                layout.View.SetFormatForTest(IconExportFormat.Path);
                var expectedFullPath = layout.View.FullExportText;
                copied = null;
                layout.View.DispatchKeyForTest("Enter", KeyModifiers.None, fromInput: true);
                PumpDelay(host, 80);
                runner.Check("Path 预览复制完整原始 PathData（含画布标记、不被预览截断）",
                    copied == expectedFullPath && copied.StartsWith("M", StringComparison.Ordinal)
                    && layout.View.DataPreviewText.Length <= expectedFullPath.Length);

                runner.Check("未悬停数据预览时不渲染复制按钮节点", host.MountedByClass("ipg-copy-btn").Count == 0);
                layout.View.SetPreviewHoverForTest(true);
                host.PumpFrames();
                var copyBtns = host.MountedByClass("ipg-copy-btn");
                runner.Check("悬停数据预览后渲染复制按钮节点", copyBtns.Count == 1);
                copied = null;
                host.Host.Root.Input.DispatchClick(copyBtns[0]);
                PumpDelay(host, 80);
                runner.Check("点击复制图标复制完整 Path 并显示提示",
                    copied == expectedFullPath && layout.View.StatusTextValue.Length > 0);
                layout.View.SetPreviewHoverForTest(false);
                host.PumpFrames();
                runner.Check("移出数据预览后复制按钮节点移除", host.MountedByClass("ipg-copy-btn").Count == 0);

                runner.Check("整个画廊交互过程未向宿主请求关闭布局（无粘贴到前台）", ctx.ClosedWith is null);

                layout.Catalog.SetPageSize(240);
                var favCountBefore = layout.Catalog.Favorites.Count;
                layout.View.WriteClipboardOverride = null;
                layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
                host.Unmount();

                var layout2 = (IconGalleryLayout)galleryHandler.CreateLayout(new ProbeLayoutContext(pluginContext, "gallery"), LauncherInput.FromText("iconpacks rocket"))!;
                try
                {
                    using var host2 = new HeadlessGalleryHost(938, 620, false, pump);
                    host2.MountLayout(layout2);
                    PumpDelay(host2, 120);
                    runner.Check("新实例画廊继承持久化的页大小与颜色/格式偏好",
                        layout2.Catalog.PageSize == 240 && layout2.PageItems.Count == 31
                        && layout2.Catalog.DefaultFormat == IconExportFormat.Path
                        && layout2.Catalog.PreviewColorHex.Equals("#D13438", StringComparison.OrdinalIgnoreCase),
                        $"ps={layout2.PageItems.Count}, fmt={layout2.Catalog.DefaultFormat}");
                    runner.Check("新实例收藏与最近导出记录完整保留（跨实例持久化）",
                        layout2.Catalog.Favorites.Count == favCountBefore && favCountBefore >= 1 && layout2.Catalog.Recents.Count >= 1);
                    runner.Check("iconpacks rocket 初始前缀正确提取为 rocket",
                        layout2.SearchText == "rocket" && layout2.FilteredCount == 31, $"q={layout2.SearchText}, count={layout2.FilteredCount}");

                    TranslationProvider.SetCulture(CultureInfo.GetCultureInfo("zh-CN"));
                    host2.PumpFrames();
                    runner.Check("语言切换后画廊标题键解析为中文",
                        Strings.gallery_title.CurrentValue == "图标库画廊", Strings.gallery_title.CurrentValue);
                    TranslationProvider.SetCulture(CultureInfo.GetCultureInfo("en-US"));
                    host2.PumpFrames();
                    runner.Check("语言切回英文后标题键解析为英文",
                        Strings.gallery_title.CurrentValue == "IconPacks.Gallery");
                    TranslationProvider.SetCulture(CultureInfo.GetCultureInfo("zh-CN"));
                    host2.PumpFrames();
                }
                finally { layout2.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
        }
        finally
        {
            plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        try { Directory.Delete(dataDir, true); } catch { }
    }

    private static void RunConvertShapeToPathTests(TestRunner runner, string stagedDir)
    {
        Console.WriteLine("\n== convertShapetoPath AwAUI 转换与对比面板 UI 测试 ==");
        var pump = NewPump();
        var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-convert-uitest-" + Guid.NewGuid().ToString("N"));
        var sampleDir = Path.Combine(dataDir, "svgs");
        Directory.CreateDirectory(sampleDir);
        var ctxData = new ProbePluginContext(stagedDir, dataDir, dispatcher: pump);
        var plugin = CreateGalleryPlugin(ctxData);

        try
        {
            var sampleSvg = Path.Combine(sampleDir, "two-color.svg");
            File.WriteAllText(sampleSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\"><rect x=\"4\" y=\"4\" width=\"56\" height=\"56\" rx=\"14\" fill=\"#5145cd\"/><circle cx=\"28\" cy=\"32\" r=\"12\" fill=\"#65f0da\"/><circle cx=\"38\" cy=\"32\" r=\"12\" fill=\"#ffd166\"/></svg>");

            var handlers = plugin.GetHandlers();
            var convertHandler = (IUiCommandHandler)handlers["convert-shape-to-path"];
            var convertMatcher = (IInputMatcher)handlers["convert-shape-to-path"];
            var svgFileInput = LauncherInput.FromFiles(string.Empty, new[] { new FileItem(sampleSvg, false) });
            runner.Check("转换处理器匹配 SVG 文件与中英文关键词，忽略无关文本/PNG",
                convertMatcher.CanMatch(svgFileInput)
                && convertMatcher.CanMatch(LauncherInput.FromText("convertShapetoPath"))
                && convertMatcher.CanMatch(LauncherInput.FromText("SVG转路径"))
                && convertMatcher.CanMatch(LauncherInput.FromText("svg to path"))
                && !convertMatcher.CanMatch(LauncherInput.FromText("chrome browser"))
                && !convertMatcher.CanMatch(LauncherInput.FromFiles(string.Empty, new[] { new FileItem(Path.Combine(sampleDir, "x.png"), false) })));

            var emptyCtx = new ProbeLayoutContext(ctxData, "convert-shape-to-path");
            var emptyLayout = (ConvertShapeToPathLayout)convertHandler.CreateLayout(emptyCtx, LauncherInput.FromText("SVG转路径"))!;
            try
            {
                using var hostEmpty = new HeadlessGalleryHost(960, 560, false, pump);
                hostEmpty.MountLayout(emptyLayout);
                hostEmpty.PumpFrames();
                runner.Check("无附件时提示从启动器传入 SVG 文件且禁用复制",
                    emptyLayout.SourceFilePath is null && !emptyLayout.IsConverting && emptyLayout.PathDataValue.Length == 0
                    && !emptyLayout.View.CopyEnabled && emptyLayout.View.OriginalPlaceholder.Length > 0
                    && hostEmpty.MountedByClass("ipc-root").Count == 1);
            }
            finally { emptyLayout.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

            var ctx = new ProbeLayoutContext(ctxData, "convert-shape-to-path");
            var layout = (ConvertShapeToPathLayout)convertHandler.CreateLayout(ctx, svgFileInput)!;
            try
            {
                using var host = new HeadlessGalleryHost(960, 560, false, pump);
                host.MountLayout(layout);
                host.PumpUntil(layout.PendingLoadTask);
                PumpDelay(host, 300);

                string? copied = null;
                var copyCount = 0;
                layout.WriteClipboardOverride = s => { copied = s; copyCount++; return Task.CompletedTask; };

                runner.Check("从 LauncherInput.Items 创建 ConvertShapeToPathLayout 并忽略旧 Text",
                    layout.SourceFilePath == Path.GetFullPath(sampleSvg) && layout.PathDataValue.Length > 0);
                runner.Check("转换完成且生成非空 PathData，左侧原图与右侧预览均为 AwAUI ImageSource",
                    layout.PathDataValue.Length > 20 && layout.View.OriginalImage is not null && layout.View.ConvertedImage is not null);
                runner.Check("转换成功后 DOM 存在预览 img 节点", host.MountedByTag("img") is not null);
                runner.Check("右侧状态栏显示完成与字符数，Path 长度与文案一致",
                    layout.View.StatusBadgeText.Contains(layout.PathDataValue.Length.ToString(), StringComparison.Ordinal)
                    && layout.View.PathLengthText.Contains(layout.PathDataValue.Length.ToString(), StringComparison.Ordinal));
                runner.Check("数据框显示未截断前缀一致的 Path 文本",
                    layout.View.DataPreviewText.Length > 0 && layout.PathDataValue.StartsWith(layout.View.DataPreviewText, StringComparison.Ordinal));

                runner.Check("未悬停时不渲染复制按钮", host.MountedByClass("ipc-copy-btn").Count == 0);
                layout.View.SetPreviewHoverForTest(true);
                host.PumpFrames();
                var copyBtns = host.MountedByClass("ipc-copy-btn");
                runner.Check("数据框悬停显示复制按钮（DOM）", copyBtns.Count == 1);
                copied = null;
                host.Host.Root.Input.DispatchClick(copyBtns[0]);
                PumpDelay(host, 80);
                runner.Check("点击复制按钮复制完整 PathData 并显示提示且布局不关闭",
                    copied == layout.PathDataValue && layout.View.StatusTextValue.Length > 0 && ctx.ClosedWith is null);
                layout.View.SetPreviewHoverForTest(false);
                host.PumpFrames();
                runner.Check("移出数据框隐藏复制按钮（DOM）", host.MountedByClass("ipc-copy-btn").Count == 0);

                copied = null;
                copyCount = 0;
                layout.View.HandleKeyForTest("Enter", KeyModifiers.None);
                PumpDelay(host, 80);
                runner.Check("按 Enter 也只复制 PathData 且不请求宿主动作", copied == layout.PathDataValue && copyCount == 1 && ctx.ClosedWith is null);

                layout.View.HandleKeyForTest("Enter", KeyModifiers.Control);
                PumpDelay(host, 60);
                runner.Check("Ctrl+Enter 不触发转换面板额外动作", copyCount == 1 && ctx.ClosedWith is null);
                var coHandled = layout.View.HandleKeyForTest("o", KeyModifiers.Control);
                var cvHandled = layout.View.HandleKeyForTest("v", KeyModifiers.Control);
                runner.Check("转换面板不再处理 Ctrl+O 和 Ctrl+V", !coHandled && !cvHandled);

                var unsupportedSvg = Path.Combine(sampleDir, "unsupported.svg");
                File.WriteAllText(unsupportedSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><rect width=\"10\" height=\"10\"/><text x=\"1\" y=\"20\">Hi</text></svg>");
                host.PumpUntil(layout.View.LoadSvgFileAsync(unsupportedSvg));
                runner.Check("svg_union 不支持的内容在右侧报错、禁用复制且不残留旧 PathData",
                    !string.IsNullOrEmpty(layout.View.LastErrorMessage) && layout.PathDataValue.Length == 0
                    && !layout.View.CopyEnabled && layout.View.PathPlaceholder.Length > 0);

                var emptySvg = Path.Combine(sampleDir, "empty.svg");
                File.WriteAllText(emptySvg, "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'></svg>");
                host.PumpUntil(layout.View.LoadSvgFileAsync(emptySvg));
                runner.Check("空 SVG 显示无可绘制图形的提示并禁用复制",
                    layout.View.LastErrorMessage != null && layout.PathDataValue.Length == 0 && !layout.View.CopyEnabled);

                host.PumpUntil(layout.View.LoadSvgFileAsync(Path.Combine(sampleDir, "missing.svg")));
                runner.Check("不存在的 SVG 文件给出错误提示且不产生 PathData",
                    layout.View.LastErrorMessage != null && layout.PathDataValue.Length == 0 && layout.SourceFilePath is null);

                var txtPath = Path.Combine(sampleDir, "note.txt");
                File.WriteAllText(txtPath, "hello");
                host.PumpUntil(layout.View.LoadSvgFileAsync(txtPath));
                runner.Check("非 .svg 文件给出类型错误提示", layout.View.LastErrorMessage != null && layout.PathDataValue.Length == 0);

                host.PumpUntil(layout.View.LoadSvgFileAsync(sampleSvg));
                runner.Check("错误后重新输入新 SVG 能恢复并生成新的 PathData 与双图预览",
                    layout.PathDataValue.Length > 20 && layout.View.LastErrorMessage is null
                    && layout.View.OriginalImage is not null && layout.View.ConvertedImage is not null);

                using (var darkHost = new HeadlessGalleryHost(960, 560, true, pump))
                {
                    var darkLayout = (ConvertShapeToPathLayout)convertHandler.CreateLayout(new ProbeLayoutContext(ctxData, "convert-shape-to-path"), svgFileInput)!;
                    try
                    {
                        darkHost.Mount(darkLayout.Root);
                        darkHost.PumpUntil(darkLayout.PendingLoadTask);
                        runner.Check("深色主题转换布局正常生成预览", darkLayout.PathDataValue.Length > 0 && darkLayout.View.OriginalImage is not null);
                    }
                    finally { darkLayout.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                }

                runner.Check("转换面板全程不关闭宿主布局", ctx.ClosedWith is null && emptyCtx.ClosedWith is null);
            }
            finally
            {
                layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        try { Directory.Delete(dataDir, true); } catch { }
    }

    private static void RunCrossContextAwAuiLifecycleTest(TestRunner runner, string stagedDir)
    {
        Console.WriteLine("\n== 跨隔离 ALC AwAUI 组件挂载、原生转换与完整卸载回收测试 ==");
        var installDir = Path.Combine(Path.GetTempPath(), "iconpacks-ipc-xctx-" + Guid.NewGuid().ToString("N"));
        var dataDir = installDir + "-data";
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(dataDir);
        foreach (var file in Directory.GetFiles(stagedDir, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(installDir, Path.GetRelativePath(stagedDir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }

        var pump = NewPump();
        WeakReference alcWeak, layoutWeak, viewWeak, pluginWeak, asmWeak;
        ExecuteCrossContextAwAui(installDir, dataDir, pump, out alcWeak, out layoutWeak, out viewWeak, out pluginWeak, out asmWeak, runner);

        for (var i = 0; i < 15; i++)
        {
            pump.Drain();
            if (!alcWeak.IsAlive && !layoutWeak.IsAlive && !viewWeak.IsAlive && !pluginWeak.IsAlive && !asmWeak.IsAlive) break;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            Thread.Sleep(100);
        }

        runner.Check("跨 ALC 卸载后 AssemblyLoadContext 已回收（alcAlive=false）", !alcWeak.IsAlive, $"alcAlive={alcWeak.IsAlive}");
        runner.Check("跨 ALC 卸载后 ILayout 实例与 AwAUI View 组件实例均被回收（无宿主残留引用）",
            !layoutWeak.IsAlive && !viewWeak.IsAlive, $"layoutAlive={layoutWeak.IsAlive}, viewAlive={viewWeak.IsAlive}");
        runner.Check("跨 ALC 卸载后插件入口实例与入口程序集均被回收",
            !pluginWeak.IsAlive && !asmWeak.IsAlive, $"pluginAlive={pluginWeak.IsAlive}, asmAlive={asmWeak.IsAlive}");

        var unlocked = true;
        foreach (var name in new[] { "IconPacks.Gallery.dll", "IconPacks.Tags.dll", "IconPacks.Lucide.dll", "svg_union.dll" })
        {
            try
            {
                using var fs = new FileStream(Path.Combine(installDir, name), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex)
            {
                unlocked = false;
                Console.WriteLine($"  文件仍被锁定 {name}: {ex.Message}");
            }
        }
        runner.Check("跨 ALC 转换并卸载后所有托管/原生安装文件均可独占读写、无文件锁", unlocked);

        try { Directory.Delete(installDir, true); } catch { }
        try { Directory.Delete(dataDir, true); } catch { }
    }

    private static void ExecuteCrossContextAwAui(
        string installDir, string dataDir, PumpDispatcher pump,
        out WeakReference alcWeak, out WeakReference layoutWeak, out WeakReference viewWeak,
        out WeakReference pluginWeak, out WeakReference asmWeak, TestRunner runner)
    {
        var alc = new Program.IsolatedPluginLoadContext(Path.Combine(installDir, "IconPacks.Gallery.dll"));
        alcWeak = new WeakReference(alc, trackResurrection: true);
        var entryAsm = alc.LoadEntry(Path.Combine(installDir, "IconPacks.Gallery.dll"));
        asmWeak = new WeakReference(entryAsm, trackResurrection: true);
        var pluginType = entryAsm.GetType("IconPacks.Gallery.IconGalleryPlugin", throwOnError: true)!;
        var plugin = (IPlugin)Activator.CreateInstance(pluginType)!;
        pluginWeak = new WeakReference(plugin, trackResurrection: true);
        var ctx = new ProbePluginContext(installDir, dataDir, dispatcher: pump);

        plugin.InitializeAsync(ctx, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();

        var svgFile = Path.Combine(dataDir, "cross-sample.svg");
        File.WriteAllText(svgFile, "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'><rect x='4' y='4' width='40' height='40' rx='8' fill='#ff0000'/><circle cx='38' cy='38' r='20' fill='#00ff00'/></svg>");

        var galleryCtx = new ProbeLayoutContext(ctx, "gallery");
        var galleryLayout = (ILayout)((IUiCommandHandler)handlers["gallery"]!).CreateLayout(galleryCtx, LauncherInput.FromText("icon home"))!;
        layoutWeak = new WeakReference(galleryLayout, trackResurrection: true);
        var viewObj = galleryLayout.GetType().GetProperty("View", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(galleryLayout)!;
        viewWeak = new WeakReference(viewObj, trackResurrection: true);
        runner.Check("跨 ALC 加载的画廊 View 组件来自插件独立 ALC 而契约 Root 为普通节点树",
            viewObj is Component && AssemblyLoadContext.GetLoadContext(viewObj.GetType().Assembly) != AssemblyLoadContext.Default
            && galleryLayout.Root is not Component);

        using (var host = new HeadlessGalleryHost(938, 620, false, pump))
        {
            host.MountLayout(galleryLayout);
            PumpDelay(host, 250);
            var cardCount = host.MountedByClass("ipg-card").Count;
            runner.Check("跨 ALC 挂载的画廊在宿主 Headless 视图中真实渲染 120 张卡片",
                cardCount == 120, $"domCards={cardCount}");
            host.Unmount();
        }

        using (var host2 = new HeadlessGalleryHost(960, 560, true, pump))
        {
            var convertCtx = new ProbeLayoutContext(ctx, "convert-shape-to-path");
            var convertLayout = (ILayout)((IUiCommandHandler)handlers["convert-shape-to-path"]!).CreateLayout(
                convertCtx, LauncherInput.FromFiles(string.Empty, new[] { new FileItem(svgFile, false) }))!;
            host2.MountLayout(convertLayout);
            var convertPending = (Task)convertLayout.GetType().GetProperty("PendingLoadTask", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(convertLayout)!;
            host2.PumpUntil(convertPending);
            PumpDelay(host2, 150);
            var pathProp = convertLayout.GetType().GetProperty("PathDataValue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            var pathVal = (string?)pathProp.GetValue(convertLayout) ?? "";
            runner.Check("跨 ALC 加载的转换面板在宿主 Default 视图中完成原生 svg_union 转换并渲染",
                pathVal.Length > 20 && host2.MountedByClass("ipc-data-preview").Count == 1, $"pathLen={pathVal.Length}");
            host2.Unmount();
            convertLayout.DisposeAsync().AsTask().GetAwaiter().GetResult();
            convertLayout = null!;
            convertPending = null!;
        }

        galleryLayout.DisposeAsync().AsTask().GetAwaiter().GetResult();
        galleryLayout = null!;
        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        SharedEchoesCleanup.Release(alc);
        alc.Unload();

        plugin = null!;
        pluginType = null!;
        entryAsm = null!;
        handlers = null!;
        viewObj = null!;
        ctx = null!;
    }

    public static int RunScreenshot(string outputPath, bool dark, string scenario, string stagedDir, string? svgPath = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            var pump = NewPump();
            var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-shot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
            var pluginContext = new ProbePluginContext(stagedDir, dataDir, dispatcher: pump);
            var plugin = CreateGalleryPlugin(pluginContext);
            TranslationProvider.SetCulture(CultureInfo.GetCultureInfo("zh-CN"));

            try
            {
                if (scenario == "convert")
                {
                    var svg = svgPath;
                    if (string.IsNullOrWhiteSpace(svg) || !File.Exists(svg))
                    {
                        svg = Path.Combine(dataDir, "sample.svg");
                        File.WriteAllText(svg, "<svg xmlns='http://www.w3.org/2000/svg' width='64' height='64' viewBox='0 0 64 64'><rect x='2' y='2' width='60' height='60' rx='16' fill='#5145cd'/><circle cx='26' cy='32' r='11' fill='#65f0da'/><rect x='32' y='22' width='18' height='20' rx='4' fill='#ffd166'/></svg>");
                    }
                    using var host = new HeadlessGalleryHost(960, 560, dark, pump, dark ? "#4CC2FF" : "#0067C0");
                    var input = LauncherInput.FromFiles(string.Empty, new[] { new FileItem(svg, false) });
                    var layout = (ConvertShapeToPathLayout)((IUiCommandHandler)plugin.GetHandlers()["convert-shape-to-path"]!)
                        .CreateLayout(new ProbeLayoutContext(pluginContext, "convert-shape-to-path") { ThemeRoot = host.Host.Root.RootElement }, input)!;
                    host.MountLayout(layout);
                    host.PumpUntil(layout.PendingLoadTask);
                    PumpDelay(host, 400);
                    host.SaveScreenshot(outputPath);
                    layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    Console.WriteLine($"已保存 AwAUI 截图 {outputPath}（{scenario}，{(dark ? "dark" : "light")}，{layout.PathDataValue.Length} 字符）");
                    return 0;
                }

                var initialText = scenario switch
                {
                    "search" => "icon arrow",
                    "rocket" => "icon rocket",
                    "pack" => "icon camera",
                    "empty" => "icon zzzzznotfound",
                    _ => "icon home",
                };
                using var galleryHost = new HeadlessGalleryHost(938, 620, dark, pump, dark ? "#4CC2FF" : "#0067C0");
                var gallery = (IconGalleryLayout)((IUiCommandHandler)plugin.GetHandlers()["gallery"]!)
                    .CreateLayout(new ProbeLayoutContext(pluginContext, "gallery") { ThemeRoot = galleryHost.Host.Root.RootElement }, LauncherInput.FromText(initialText))!;
                galleryHost.MountLayout(gallery);
                PumpDelay(galleryHost, 300);

                if (scenario == "pack")
                {
                    var matIdx = gallery.View.PackOptions.FindIndex(o => o.Value == "Material");
                    gallery.View.ApplyPackIndex(matIdx);
                    gallery.View.RunSearchNow();
                }
                if (scenario is "hover" or "copyHover" or "pathHover")
                    gallery.View.SetPreviewHoverForTest(true);
                if (scenario == "pathHover")
                    gallery.View.SetFormatForTest(IconExportFormat.Path);
                if (scenario is "selHover" or "segHover")
                    gallery.View.SetFormatForTest(IconExportFormat.Svg);
                if (scenario == "favorites")
                {
                    gallery.Catalog.ToggleFavorite(gallery.PageItems[0].Entry.QualifiedName);
                    gallery.Catalog.ToggleFavorite(gallery.PageItems[2].Entry.QualifiedName);
                    gallery.View.SetModeForTest(IconGalleryMode.Favorites);
                }
                PumpDelay(galleryHost, 300);
                galleryHost.SaveScreenshot(outputPath);
                gallery.DisposeAsync().AsTask().GetAwaiter().GetResult();
                Console.WriteLine($"已保存 AwAUI 截图 {outputPath}（{scenario}，{(dark ? "dark" : "light")}）");
                return 0;
            }
            finally
            {
                plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
                try { Directory.Delete(dataDir, true); } catch { }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("截图失败：" + ex);
            return 1;
        }
    }
}
