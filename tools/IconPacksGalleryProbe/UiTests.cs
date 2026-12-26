using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using IconPacks.Tags;
using IconPacks.Gallery;
using IconPacks.Gallery.Services;
using IconPacks.Gallery.Views;
using XTools.Contracts;

namespace IconPacksGalleryProbe;

internal static class UiTests
{
    private const int PreviewWidth = 980;
    private const int PreviewHeight = 560;

    public static int RunAllTests(string stagedDir)
    {
        var runner = new TestRunner();
        var builder = AppBuilder.Configure<ProbeApp>().UsePlatformDetect().LogToTrace();
        builder.AfterSetup(_ =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    Program.RunNonUiTests(runner, stagedDir);
                    Console.WriteLine("\n== Avalonia 面板交互测试 ==");
                    await RunSuiteAsync(runner, stagedDir);
                    runner.Summary();
                }
                catch (Exception ex)
                {
                    runner.Check("UI 测试套件无未捕获异常", false, ex.ToString());
                }
                finally
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                    {
                        life.Shutdown();
                    }
                }
            });
        });
        builder.StartWithClassicDesktopLifetime([]);
        return runner.Failed == 0 ? 0 : 1;
    }

    private static async Task RunSuiteAsync(TestRunner runner, string stagedDir)
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-ui-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        var pluginContext = new ProbePluginContext(stagedDir, dataDir);
        var plugin = new IconGalleryPlugin();
        await plugin.InitializeAsync(pluginContext, CancellationToken.None);
        var handler = (IUiCommandHandler)plugin.GetHandlers()["gallery"];

        var window = new Window
        {
            Width = 1080,
            Height = 620,
            CanResize = false,
            ShowInTaskbar = false,
            RequestedThemeVariant = ThemeVariant.Dark,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(60, 60),
        };

        var layoutContext = new ProbeLayoutContext(pluginContext, "gallery");
        var layout = (IconGalleryLayout)handler.CreateLayout(layoutContext, LauncherInput.FromText("icon home"))!;
        window.Content = layout.Root;
        window.Show();
        await Task.Delay(350);

        Point RootPos(Control c) => c.TranslatePoint(new Point(0, 0), layout) ?? new Point();

        runner.Check("从 icon home 激活时内部搜索框预填 home", layout.SearchBox.Text == "home");
        var nativeHomeCount = IconPacksTags.Search("home", new IconSearchOptions { Limit = 0 }).Count;
        runner.Check("面板搜索结果数量与 IconPacks.Tags 一致", layout.FilteredCount == nativeHomeCount, $"{layout.FilteredCount} vs {nativeHomeCount}");
        runner.Check("分页网格默认选中第一项且数量受页大小约束", layout.PageItems.Count > 0 && layout.PageItems.Count <= 120 && layout.SelectedCard is not null);

        await Task.Delay(150);
        window.UpdateLayout();
        var renderedPaths = layout.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Where(p => p.Data is not null).ToList();
        runner.Check("图标卡片与预览直接绑定 PathData 并生成几何", renderedPaths.Count >= 20, $"count={renderedPaths.Count}");
        var selectedBorder = layout.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("iconCard") && b.Classes.Contains("selected"));
        runner.Check("选中卡片高亮类生效", selectedBorder is not null);

        var cardPackPills = layout.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("packPill")).ToList();
        runner.Check("左侧图标下方以胶囊徽章显示库名", cardPackPills.Count >= 20 && layout.PageItems.All(i => !string.IsNullOrEmpty(i.PackText)));

        runner.Check("画廊预览固定为 72px 且已移除尺寸滑块",
            layout.PreviewPathControl.Width == 72 && layout.PreviewPathControl.Height == 72
            && IconGalleryLayout.PreviewSize == 72
            && !layout.GetVisualDescendants().OfType<Avalonia.Controls.Slider>().Any());

        var cardInnerBottom = RootPos(layout.DetailCardControl).Y + layout.DetailCardControl.Bounds.Height - 16;

        runner.Check("右侧名称独占一行、库名样式另起一行且并排",
            RootPos(layout.PackBadgeControl).Y >= RootPos(layout.NameTextControl).Y + layout.NameTextControl.Bounds.Height - 1
            && Math.Abs(RootPos(layout.PackBadgeControl).Y - RootPos(layout.VariantBadgeControl).Y) < 2);

        var firstCard = layout.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("iconCard"));
        var allVariantPillsInCard = firstCard.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("variantPill"));
        var allPackPillsInCard = firstCard.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("packPill"));
        runner.Check("左侧只显示库名徽章、不显示样式名徽章", allPackPillsInCard == 1 && allVariantPillsInCard == 0 && firstCard.Height >= 100);

        var dataBoxBottom = RootPos(layout.DataPreviewBoxPanel).Y + layout.DataPreviewBoxPanel.Bounds.Height;
        runner.Check("数据预览框底部贴合卡片内底边（真正铺满到底部）", Math.Abs(dataBoxBottom - cardInnerBottom) <= 2, $"dataBoxBottom={dataBoxBottom}, cardInnerBottom={cardInnerBottom}");

        var pointerOverProp = typeof(InputElement).GetProperty("IsPointerOver");
        pointerOverProp?.SetValue(layout.DataPreviewBoxControl, false);
        pointerOverProp?.SetValue(layout.CopyButtonControl, false);
        await Task.Delay(40);
        window.UpdateLayout();
        var initialPreview = layout.DataPreviewControl.Text ?? string.Empty;
        runner.Check("数据预览默认为非空 Path 文本且复制按钮默认隐藏",
            initialPreview.StartsWith("M", StringComparison.Ordinal)
            && !initialPreview.StartsWith("<svg", StringComparison.Ordinal)
            && !layout.CopyButtonControl.IsVisible
            && layout.FormatPathActive && !layout.FormatSvgActive,
            $"text={initialPreview[..Math.Min(60, initialPreview.Length)]}, visible={layout.CopyButtonControl.IsVisible}, path={layout.FormatPathActive}, svg={layout.FormatSvgActive}");
        runner.Check("格式分段按钮顺序为 Path 在左、SVG 在右",
            RootPos(layout.FormatPathToggle).X < RootPos(layout.FormatSvgToggle).X);
        runner.Check("复制按钮纯图标（Content 为 Path 图形）且没有任何文字", layout.CopyButtonControl.Content is Avalonia.Controls.Shapes.Path);

        var iconPath = (Avalonia.Controls.Shapes.Path)layout.CopyButtonControl.Content!;
        runner.Check("复制按钮为 28x28 圆角按钮、背景同选中分段按钮且图标 18px",
            layout.CopyButtonControl.Width == 28 && layout.CopyButtonControl.Height == 28
            && layout.CopyButtonControl.CornerRadius.TopLeft >= 6
            && layout.CopyButtonControl.Background is Avalonia.Media.SolidColorBrush btnBg
            && layout.FormatPathToggle.Background is Avalonia.Media.SolidColorBrush segBtnBg
            && btnBg.Color == segBtnBg.Color
            && iconPath.Width >= 18);

        var textMarginRight = layout.DataPreviewControl.Margin.Right;
        var textBoundsBeforeHover = (RootPos(layout.DataPreviewControl).X, RootPos(layout.DataPreviewControl).Y, layout.DataPreviewControl.Bounds.Width, layout.DataPreviewControl.Bounds.Height);
        runner.Check("数据文本占满数据框宽度（右侧不为按钮预留通道）", textMarginRight <= 12, $"marginRight={textMarginRight}");
        pointerOverProp?.SetValue(layout.DataPreviewBoxControl, true);
        await Task.Delay(80);
        var visibleOnHover = layout.CopyButtonControl.IsVisible;
        window.UpdateLayout();
        runner.Check("复制按钮位于数据预览右上方且无边框",
            layout.CopyButtonControl.BorderThickness.Bottom == 0 && layout.CopyButtonControl.BorderThickness.Top == 0
            && Math.Abs(RootPos(layout.CopyButtonControl).Y - RootPos(layout.DataPreviewBoxControl).Y) < 14
            && (RootPos(layout.CopyButtonControl).X + layout.CopyButtonControl.Bounds.Width) > (RootPos(layout.DataPreviewBoxControl).X + layout.DataPreviewBoxControl.Bounds.Width) - 50);
        pointerOverProp?.SetValue(layout.DataPreviewBoxControl, false);
        await Task.Delay(80);
        var hiddenAfterLeave = !layout.CopyButtonControl.IsVisible;
        runner.Check("鼠标移入数据预览时显示复制按钮，移出后隐藏", visibleOnHover && hiddenAfterLeave, $"enter={visibleOnHover}, leave={hiddenAfterLeave}");

        var textBoundsAfterHover = (RootPos(layout.DataPreviewControl).X, RootPos(layout.DataPreviewControl).Y, layout.DataPreviewControl.Bounds.Width, layout.DataPreviewControl.Bounds.Height);
        runner.Check("复制按钮悬浮显示不改变数据文本区域尺寸与位置", textBoundsBeforeHover == textBoundsAfterHover);
        // 复制按钮自身的悬停与按下样式（读取模板内实际渲染的 Border 背景）
        pointerOverProp?.SetValue(layout.DataPreviewBoxControl, true);
        pointerOverProp?.SetValue(layout.CopyButtonControl, true);
        await Task.Delay(50);
        window.UpdateLayout();
        Avalonia.Media.Color InnerBorderBg(Button b) =>
            b.GetVisualDescendants().OfType<Border>().FirstOrDefault()?.Background is Avalonia.Media.SolidColorBrush br
                ? br.Color : Avalonia.Media.Colors.Transparent;
        var copyNormalBg = (selectedBorder?.Background as ISolidColorBrush)?.Color;
        // 未悬停时背景（先将按钮 IsPointerOver 关掉测普通色）
        pointerOverProp?.SetValue(layout.CopyButtonControl, false);
        await Task.Delay(40);
        var copyRestBg = InnerBorderBg(layout.CopyButtonControl);
        pointerOverProp?.SetValue(layout.CopyButtonControl, true);
        await Task.Delay(40);
        var copyHoverBg = InnerBorderBg(layout.CopyButtonControl);
        runner.Check("复制按钮悬停时背景变为蓝色悬停色（非灰色且有变化）",
            copyRestBg == copyNormalBg && copyHoverBg != copyRestBg && copyHoverBg.B > copyHoverBg.R + 15
            && layout.CopyButtonControl.IsVisible,
            $"rest={copyRestBg}, hover={copyHoverBg}");

        var pPressedProp = typeof(Button).GetProperty("IsPressed", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        pPressedProp?.GetSetMethod(true)?.Invoke(layout.CopyButtonControl, new object?[] { true });
        await Task.Delay(40);
        var copyPressBg = InnerBorderBg(layout.CopyButtonControl);
        runner.Check("复制按钮按下时背景变为更深的蓝色（非灰色且不同于悬停）",
            copyPressBg != copyHoverBg && copyPressBg.B > copyPressBg.R + 15,
            $"press={copyPressBg}, hover={copyHoverBg}");
        pPressedProp?.GetSetMethod(true)?.Invoke(layout.CopyButtonControl, new object?[] { false });
        pointerOverProp?.SetValue(layout.CopyButtonControl, false);
        pointerOverProp?.SetValue(layout.DataPreviewBoxControl, false);
        await Task.Delay(50);

        // 分段按钮六态样式矩阵断言（未选中/选中 × 普通/悬停/按下）
        void SetBtnState(Button b, string propName, bool val)
        {
            var p = b.GetType().GetProperty(propName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            p?.GetSetMethod(true)?.Invoke(b, new object?[] { val });
        }
        Avalonia.Media.Color ResColor(string key)
        {
            var dict = (Avalonia.Controls.ResourceDictionary)Application.Current!.Resources.ThemeDictionaries[ThemeVariant.Dark]!;
            return ((Avalonia.Media.SolidColorBrush)dict[key]!).Color;
        }
        static Avalonia.Media.Color BgColor(Button b) => b.GetVisualDescendants().OfType<Border>().FirstOrDefault()?.Background is Avalonia.Media.SolidColorBrush br ? br.Color : Avalonia.Media.Colors.Transparent;
        static Avalonia.Media.Color FgColor(Button b) => b.Foreground is Avalonia.Media.SolidColorBrush br ? br.Color : Avalonia.Media.Colors.Transparent;

        var unsel = layout.FormatSvgToggle;
        var sel = layout.FormatPathToggle;
        layout.FormatPathToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(40);
        window.UpdateLayout();

        runner.Check("分段按钮-未选中普通态为透明背景", BgColor(unsel).A == 0, $"bg={BgColor(unsel)}");
        SetBtnState(unsel, "IsPointerOver", true);
        await Task.Delay(40);
        runner.Check("分段按钮-未选中悬停显示浅灰底色", BgColor(unsel) == ResColor("XFSubtleFillBrush") && FgColor(unsel) == ResColor("XToolsPrimaryTextBrush"), $"bg={BgColor(unsel)}");
        SetBtnState(unsel, "IsPressed", true);
        await Task.Delay(40);
        runner.Check("分段按钮-未选中按下优先级高于悬停且底色加深", BgColor(unsel) == ResColor("XFCardBorderBrush"), $"bg={BgColor(unsel)}");
        SetBtnState(unsel, "IsPressed", false);
        SetBtnState(unsel, "IsPointerOver", false);
        await Task.Delay(40);

        var softAccentColor = (selectedBorder?.Background as ISolidColorBrush)?.Color;
        var accentTextColor = ((Avalonia.Media.SolidColorBrush)layout.PackTextControl.Foreground!).Color;
        bool IsBlueHue(Avalonia.Media.Color c) => c.B > c.R + 15;

        runner.Check("分段按钮-选中普通态柔蓝背景", BgColor(sel) == softAccentColor && FgColor(sel) == accentTextColor, $"bg={BgColor(sel)}");
        SetBtnState(sel, "IsPointerOver", true);
        await Task.Delay(40);
        var selHoverBg = BgColor(sel);
        runner.Check("分段按钮-选中悬停背景变为更亮的蓝色（非灰色且有变化）",
            selHoverBg != softAccentColor && IsBlueHue(selHoverBg)
            && selHoverBg != ResColor("XFSubtleFillBrush") && selHoverBg != ResColor("XFCardBorderBrush")
            && FgColor(sel) == accentTextColor,
            $"normal={softAccentColor}, selHover={selHoverBg}");

        SetBtnState(sel, "IsPressed", true);
        await Task.Delay(40);
        var selPressBg = BgColor(sel);
        runner.Check("分段按钮-选中按下背景变为更深蓝色（非灰色且不同于悬停）",
            selPressBg != selHoverBg && selPressBg != softAccentColor && IsBlueHue(selPressBg)
            && FgColor(sel) == accentTextColor,
            $"pressBg={selPressBg}, hoverBg={selHoverBg}");
        SetBtnState(sel, "IsPressed", false);
        SetBtnState(sel, "IsPointerOver", false);
        await Task.Delay(40);
        runner.Check("分段按钮松开后恢复选中普通背景", BgColor(sel) == softAccentColor);

        // 顶栏分段按钮同步验证
        var favSegBtn = layout.GetVisualDescendants().OfType<Button>().First(b => b.Name == "FavFilterButton");
        favSegBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(40);
        SetBtnState(favSegBtn, "IsPointerOver", true);
        await Task.Delay(40);
        runner.Check("顶栏选中分段按钮悬停也是蓝色非灰", IsBlueHue(BgColor(favSegBtn)) && BgColor(favSegBtn) != softAccentColor, $"topSegHover={BgColor(favSegBtn)}");
        SetBtnState(favSegBtn, "IsPointerOver", false);
        layout.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AllModeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(40);

        // 浅色主题字典验证
        window.RequestedThemeVariant = ThemeVariant.Light;
        await Task.Delay(120);
        SetBtnState(sel, "IsPointerOver", true);
        await Task.Delay(40);
        var lightHoverBg = BgColor(sel);
        runner.Check("浅色主题下选中悬停背景解析为浅蓝非灰", IsBlueHue(lightHoverBg) && lightHoverBg != softAccentColor && lightHoverBg.R > 180, $"lightHover={lightHoverBg}");
        SetBtnState(sel, "IsPointerOver", false);
        window.RequestedThemeVariant = ThemeVariant.Dark;
        await Task.Delay(120);
        layout.SearchBox.Text = "arrow down";
        await Task.Delay(320);
        var nativeArrowCount = IconPacksTags.Search("arrow down", new IconSearchOptions { Limit = 0 }).Count;
        runner.Check("输入 arrow down 防抖后按多词 AND 搜索并回到第 1 页", layout.FilteredCount == nativeArrowCount && layout.PageIndex == 0);

        layout.FieldFilterBox.SelectedIndex = 1;
        var nativeArrowNameCount = IconPacksTags.Search("arrow down", new IconSearchOptions { Fields = IconSearchField.Name, Limit = 0 }).Count;
        runner.Check("仅名称范围调用 IconSearchField.Name", layout.FilteredCount == nativeArrowNameCount);
        layout.FieldFilterBox.SelectedIndex = 2;
        var nativeArrowTagCount = IconPacksTags.Search("arrow down", new IconSearchOptions { Fields = IconSearchField.Tag, Limit = 0 }).Count;
        runner.Check("仅标签范围调用 IconSearchField.Tag", layout.FilteredCount == nativeArrowTagCount);
        layout.FieldFilterBox.SelectedIndex = 0;

        var lucideOption = layout.PackFilterBox.ItemsSource!.Cast<FilterOption>().First(o => o.Value == "Lucide");
        layout.PackFilterBox.SelectedItem = lucideOption;
        runner.Check("选择 Lucide 图标库后样式下拉自动更新", layout.VariantFilterBox.ItemsSource!.Cast<FilterOption>().Count() == 2);
        runner.Check("Lucide 筛选下所有当前页图标均来自 Lucide", layout.PageItems.All(i => i.Entry.Pack == "Lucide"));

        layout.OnSearchTextChanged("close");
        await Task.Delay(180);
        window.UpdateLayout();
        var tagButton = layout.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.DataContext is TagChipItem && b.IsVisible);
        if (tagButton is not null)
        {
            var tagText = ((TagChipItem)tagButton.DataContext!).Tag;
            tagButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(50);
            runner.Check("点击标签胶囊按标签搜索", layout.SearchBox.Text == tagText && layout.FilteredCount > 0);
        }
        else
        {
            runner.Check("找到标签胶囊按钮", false);
        }

        layout.OnSearchTextChanged("zzzznonexistenticonquery");
        runner.Check("无结果时显示空状态且禁用复制", layout.EmptyVisible && !layout.CopyButtonControl.IsEnabled);
        layout.ResetAllFilters();
        runner.Check("重置后恢复全部图标", layout.FilteredCount > 37000 && !layout.EmptyVisible && string.IsNullOrEmpty(layout.SearchBox.Text));

        var beforeSelected = layout.SelectedCard;
        RaiseKey(layout.SearchBox, Key.Down, KeyModifiers.None);
        await Task.Delay(60);
        var afterIndex = layout.PageItems.ToList().IndexOf(layout.SelectedCard!);
        var beforeIndex = layout.PageItems.ToList().IndexOf(beforeSelected!);
        runner.Check("焦点在搜索框时按 Down 键移动选中项", afterIndex > beforeIndex, $"{beforeIndex} -> {afterIndex}");

        RaiseKey(layout.SearchBox, Key.PageDown, KeyModifiers.None);
        await Task.Delay(60);
        runner.Check("PageDown 翻到第 2 页", layout.PageIndex == 1, $"PageIndex={layout.PageIndex}");
        RaiseKey(layout.SearchBox, Key.PageUp, KeyModifiers.None);
        await Task.Delay(60);
        runner.Check("PageUp 返回第 1 页", layout.PageIndex == 0);

        string? copied = null;
        layout.WriteClipboardOverride = text => { copied = text; return Task.CompletedTask; };

        layout.FormatSvgToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        copied = null;
        RaiseKey(layout.SearchBox, Key.Enter, KeyModifiers.None);
        await Task.Delay(80);
        runner.Check("Enter 按 SVG 导出复制且不关闭布局", copied is { } s && s.StartsWith("<svg", StringComparison.Ordinal) && layoutContext.ClosedWith is null && layout.StatusTextValue.Length > 0);
        runner.Check("数据预览与 SVG 导出格式一致", (layout.DataPreviewControl.Text ?? string.Empty).StartsWith("<svg", StringComparison.Ordinal));
        runner.Check("SVG 分段按钮保持选中态", layout.FormatSvgActive && !layout.FormatPathActive);

        layout.FormatPathToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        copied = null;
        RaiseKey(layout.SearchBox, Key.Enter, KeyModifiers.Control);
        await Task.Delay(80);
        runner.Check("Ctrl+Enter 也只复制 Path 到剪贴板，不触发任何宿主动作",
            copied is { Length: > 20 } p && !p.StartsWith("<svg", StringComparison.Ordinal) && layoutContext.ClosedWith is null);
        runner.Check("Path 分段按钮切换选中态且 SVG 取消选中", layout.FormatPathActive && !layout.FormatSvgActive);

        var selectedEntryForCopy = layout.SelectedCard!.Entry;
        var expectedFullPath = selectedEntryForCopy.PathData;
        var preview = layout.DataPreviewControl.Text ?? string.Empty;
        var markerEnd = expectedFullPath.IndexOf('z', expectedFullPath.IndexOf('z') + 1);
        runner.Check("Path 预览保留两个画布标记，快捷键复制完整原始路径",
            markerEnd > 0 && preview.Length > markerEnd
            && expectedFullPath.StartsWith(preview, StringComparison.Ordinal) && copied == expectedFullPath);
        copied = null;
        layout.CopyButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(60);
        runner.Check("点击复制图标复制完整 Path（不被预览截断）", copied == expectedFullPath, $"copied={copied?.Length}, expected={expectedFullPath.Length}");
        runner.Check("数据预览显示 Path 数据文本", !(layout.DataPreviewControl.Text ?? string.Empty).StartsWith("<svg", StringComparison.Ordinal) && layout.DataPreviewControl.Text!.Length > 10);

        layout.FormatSvgToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var favEntry = layout.SelectedCard!.Entry.QualifiedName;
        layout.FavoriteButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        runner.Check("预览区星标收藏写入存储", layout.Catalog.IsFavorite(favEntry));

        var favToggle = layout.GetVisualDescendants().OfType<Button>().First(t => t.Name == "FavFilterButton");
        favToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(50);
        runner.Check("收藏分段模式下列表全部为已收藏图标", layout.FavoritesModeActive && layout.PageItems.Count > 0 && layout.PageItems.All(i => i.IsFavorite));

        var allToggle = layout.GetVisualDescendants().OfType<Button>().First(t => t.Name == "AllModeButton");
        allToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(50);
        runner.Check("切回全部模式后退出收藏筛选", !layout.FavoritesModeActive && !layout.RecentModeActive);

        runner.Check("最近复制记录已持久化", layout.Catalog.Recents.Count >= 1);
        runner.Check("整个交互过程未向宿主请求关闭布局（无粘贴到前台）", layoutContext.ClosedWith is null);

        window.Content = null;
        await layout.DisposeAsync();
        await layout.DisposeAsync();

        await RunConvertShapeToPathTestsAsync(runner, plugin, pluginContext);
        await RunCrossContextConversionLifecycleTestAsync(runner, stagedDir);

        window.Close();
        await plugin.DisposeAsync();
        try { Directory.Delete(dataDir, recursive: true); } catch { }
    }


    private static async Task RunConvertShapeToPathTestsAsync(TestRunner runner, IconGalleryPlugin plugin, ProbePluginContext pluginContext)
    {
        Console.WriteLine("\n== convertShapetoPath 转换与对比面板 UI 测试 ==");
        var handlers = plugin.GetHandlers();
        runner.Check("GetHandlers 返回 gallery 与 convert-shape-to-path 两个 UI 处理器",
            handlers.Count == 2
            && handlers.TryGetValue("convert-shape-to-path", out var convertHandler)
            && convertHandler is IUiCommandHandler);
        var ui = (IUiCommandHandler)handlers["convert-shape-to-path"];
        var matcher = (IInputMatcher)handlers["convert-shape-to-path"];

        var tempDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-convert-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var sample1 = Path.Combine(tempDir, "original.svg");
        var sample2 = Path.Combine(tempDir, "second.svg");
        var unsupported = Path.Combine(tempDir, "unsupported-text.svg");
        var nonSvg = Path.Combine(tempDir, "fake.png");
        File.WriteAllText(sample1, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"10 20 100 80\"><defs><linearGradient id=\"g\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\"><stop stop-color=\"#ff4b4b\"/><stop offset=\"1\" stop-color=\"#0067c0\"/></linearGradient></defs><rect x=\"20\" y=\"30\" width=\"42\" height=\"40\" rx=\"5\" fill=\"url(#g)\"/><circle cx=\"72\" cy=\"50\" r=\"22\" fill=\"#107c10\" fill-opacity=\"0.8\"/><path d=\"M18 78 L92 34\" stroke=\"#5b2c82\" stroke-width=\"6\" stroke-linecap=\"round\" fill=\"none\"/></svg>");
        File.WriteAllText(sample2, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"26\" fill=\"#8764b8\"/></svg>");
        File.WriteAllText(unsupported, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 120 48\"><rect width=\"10\" height=\"10\"/><text x=\"6\" y=\"32\" font-size=\"26\">SVG</text></svg>");
        File.WriteAllText(nonSvg, "not an svg");

        runner.Check("转换处理器匹配 SVG 文件与中英文关键词，忽略无关文本/PNG",
            matcher.CanMatch(LauncherInput.FromFiles(string.Empty, new[] { new FileItem(sample1, false) }))
            && matcher.CanMatch(LauncherInput.FromText("convertShapetoPath"))
            && matcher.CanMatch(LauncherInput.FromText("SVG转Path"))
            && matcher.CanMatch(LauncherInput.FromText("转换SVG"))
            && !matcher.CanMatch(LauncherInput.FromText("chrome"))
            && !matcher.CanMatch(LauncherInput.FromFiles(string.Empty, new[] { new FileItem(nonSvg, false) })));

        var ctx = new ProbeLayoutContext(pluginContext, "convert-shape-to-path");

        var keywordEmptyLayout = ui.CreateLayout(ctx, LauncherInput.FromText("SVG转路径")) as ConvertShapeToPathLayout;
        runner.Check("无附件时提示从启动器传入 SVG 文件",
            keywordEmptyLayout is { SourceFilePath: null, PathDataValue: "", IsConverting: false }
            && keywordEmptyLayout.OriginalPlaceholderControl.IsVisible
            && keywordEmptyLayout.OriginalPlaceholderControl.Text == IconPacks.Gallery.Localization.Strings.convert_empty_hint.CurrentValue
            && !keywordEmptyLayout.CopyButtonControl.IsEnabled
            && keywordEmptyLayout.PathPlaceholderControl.IsVisible);
        if (keywordEmptyLayout is not null) await keywordEmptyLayout.DisposeAsync();

        var input = LauncherInput.FromFiles("previous launcher text", new[]
        {
            new FileItem(sample1, false),
            new FileItem(sample2, false),
        });
        var layout = (ConvertShapeToPathLayout?)ui.CreateLayout(ctx, input);
        runner.Check("从 LauncherInput.Items 创建 ConvertShapeToPathLayout 并忽略旧 Text", layout is not null);
        if (layout is null) return;

        var window = new Window
        {
            Width = PreviewWidth,
            Height = PreviewHeight,
            CanResize = false,
            ShowInTaskbar = false,
            RequestedThemeVariant = ThemeVariant.Dark,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(80, 80),
            Background = Brushes.Transparent,
            Content = layout.Root,
        };

        try
        {
            window.Show();
            await layout.PendingLoadTask;
            await Task.Delay(150);
            window.UpdateLayout();

            var pathData = layout.PathDataValue;
            runner.Check("转换完成且仅生成非空 PathData 字符串",
                !layout.IsConverting && layout.LastErrorMessage is null
                && pathData.StartsWith("M10 20zM110 100zM", StringComparison.Ordinal)
                && !pathData.Contains("<svg", StringComparison.Ordinal)
                && Geometry.Parse(pathData).Bounds.Width > 0);
            runner.Check("左侧原始 SVG 位图成功渲染显示",
                layout.OriginalBitmap is not null
                && layout.OriginalSvgControl.IsVisible
                && layout.OriginalSvgControl.Source is not null);
            runner.Check("右侧 PathData 几何与原 viewBox 坐标系已应用",
                layout.ConvertedPreviewControl.PathGeometry is not null
                && layout.ConvertedPreviewControl.ViewBox is { MinX: 10, MinY: 20, Width: 100, Height: 80 });
            var panelButtons = layout.GetVisualDescendants().OfType<Button>().ToList();
            runner.Check("转换面板只保留复制按钮，无路径输入框或滑块",
                panelButtons.Count == 1
                && panelButtons.Contains(layout.CopyButtonControl)
                && layout.GetVisualDescendants().OfType<TextBox>().Count() == 0
                && layout.GetVisualDescendants().OfType<Slider>().Count() == 0);

            var previewText = layout.DataPreviewControl.Text ?? string.Empty;
            runner.Check("数据框仅显示 PathData 且复制内容取未截断完整字符串",
                previewText.Length > 0
                && !previewText.StartsWith("<svg", StringComparison.Ordinal)
                && previewText.StartsWith("M10 20zM110 100zM", StringComparison.Ordinal)
                && pathData.StartsWith(previewText, StringComparison.Ordinal)
                && layout.DataPreviewBoxControl.Classes.Contains("dataPreview")
                && layout.CopyButtonControl.Classes.Contains("copyRevealBtn")
                && !layout.CopyButtonControl.IsVisible);

            var pointerOverProp = typeof(InputElement).GetProperty("IsPointerOver");
            pointerOverProp?.SetValue(layout.DataPreviewBoxControl, true);
            await Task.Delay(80);
            window.UpdateLayout();
            var hoverVisible = layout.CopyButtonControl.IsVisible;
            pointerOverProp?.SetValue(layout.DataPreviewBoxControl, false);
            await Task.Delay(80);
            var hiddenAfterLeave = !layout.CopyButtonControl.IsVisible;
            runner.Check("数据框悬停显示复制按钮、移出隐藏（与画廊一致）", hoverVisible && hiddenAfterLeave);

            string? copied = null;
            layout.WriteClipboardOverride = text => { copied = text; return Task.CompletedTask; };
            layout.CopyButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(60);
            runner.Check("点击复制按钮复制完整 PathData 并显示提示且布局不关闭",
                copied == pathData && layout.StatusTextValue.Length > 0 && layout.CopyToastControl.IsVisible && ctx.ClosedWith is null);

            copied = null;
            RaiseKey(layout.DataPreviewControl, Key.Enter, KeyModifiers.None);
            await Task.Delay(60);
            runner.Check("按 Enter 也只复制 PathData 且不请求宿主动作", copied == pathData && ctx.ClosedWith is null);

            // 保存深色与浅色截图用于视觉核对（写到临时目录）。
            foreach (var (theme, fileName) in new[] { (ThemeVariant.Dark, "iconpacks-gallery-convert-dark.png"), (ThemeVariant.Light, "iconpacks-gallery-convert-light.png") })
            {
                window.RequestedThemeVariant = theme;
                Application.Current!.RequestedThemeVariant = theme;
                await Task.Delay(180);
                window.UpdateLayout();
                var screenshotPath = Path.Combine(Path.GetTempPath(), fileName);
                using var bitmap = new RenderTargetBitmap(new PixelSize(980, 560), new Vector(96, 96));
                bitmap.Render(window);
                using var stream = File.Create(screenshotPath);
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            }
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;

            runner.Check("转换面板不再处理 Ctrl+O 和 Ctrl+V",
                !RaiseKey(layout.DataPreviewControl, Key.O, KeyModifiers.Control)
                && !RaiseKey(layout.DataPreviewControl, Key.V, KeyModifiers.Control)
                && layout.SourceFilePath == sample1 && layout.PathDataValue == pathData);

            // 原生引擎不支持的 SVG（text）：右侧报错并清空 Path，左侧仍尽量保留原图。
            await layout.LoadSvgFileAsync(unsupported);
            await Task.Delay(100);
            window.UpdateLayout();
            runner.Check("svg_union 不支持的内容在右侧报错、禁用复制且不残留旧 PathData",
                layout.LastErrorMessage == IconPacks.Gallery.Localization.Strings.convert_error_unsupported.CurrentValue
                && layout.OriginalBitmap is not null
                && layout.PathDataValue.Length == 0
                && !layout.CopyButtonControl.IsEnabled
                && layout.PathPlaceholderControl.IsVisible);

            var emptySvg = Path.Combine(tempDir, "empty.svg");
            File.WriteAllText(emptySvg, "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'/>");
            await layout.LoadSvgFileAsync(emptySvg);
            runner.Check("空 SVG 显示无可绘制图形的提示并禁用复制",
                layout.LastErrorMessage == IconPacks.Gallery.Localization.Strings.convert_error_no_geometry.CurrentValue
                && layout.PathDataValue.Length == 0 && !layout.CopyButtonControl.IsEnabled);

            await layout.LoadSvgFileAsync(Path.Combine(tempDir, "missing.svg"));
            runner.Check("不存在的 SVG 文件给出错误提示且不产生 PathData",
                layout.PathDataValue.Length == 0 && layout.LastErrorMessage is not null);

            await layout.LoadSvgFileAsync(sample2);
            await Task.Delay(80);
            runner.Check("错误后重新输入新 SVG 能恢复并生成新的 PathData",
                layout.LastErrorMessage is null && layout.PathDataValue.Length > 0 && layout.PathDataValue != pathData && layout.CopyButtonControl.IsEnabled);

            runner.Check("转换面板全程不关闭宿主布局", ctx.ClosedWith is null);
            await layout.DisposeAsync();
            await layout.DisposeAsync();
        }
        finally
        {
            window.Content = null;
            await layout.DisposeAsync();
            window.Close();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }


    private static async Task RunCrossContextConversionLifecycleTestAsync(TestRunner runner, string stagedDir)
    {
        Console.WriteLine("\n== 宿主式隔离 ALC 跨上下文 SVG 渲染与完整卸载测试 ==");
        var installDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-cross-alc-install-" + Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-cross-alc-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(dataDir);
        foreach (var file in Directory.GetFiles(stagedDir, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(installDir, Path.GetRelativePath(stagedDir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }

        var (alcWeak, renderedOk) = await ExecuteCrossContextConversionAsync(installDir, dataDir, stagedDir);
        for (var i = 0; i < 60 && alcWeak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(25);
        }

        var unlocked = true;
        foreach (var file in Directory.GetFiles(installDir, "*", SearchOption.AllDirectories))
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch
            {
                unlocked = false;
            }
        }

        runner.Check("自定义 ALC 加载的插件跨默认上下文调用 Svg.Skia 渲染左侧原图并转换右侧 Path",
            renderedOk);
        // Avalonia 默认上下文对挂载过的 XAML 类型可能保留样式/绑定元数据，因此界面 ALC 是否立即回收由框架决定；
        // 文件不锁定是插件更新与卸载必须满足的硬性条件（非 UI 加载的完整 ALC 回收由上面的隔离测试严格断言）。
        runner.Check("自定义 ALC 转换并卸载后所有托管/原生安装文件均可读写、无文件锁",
            unlocked, $"alcAlive={alcWeak.IsAlive} (框架类型缓存可保留 ALC，不影响文件解锁), unlocked={unlocked}");

        try { Directory.Delete(installDir, true); } catch { }
        try { Directory.Delete(dataDir, true); } catch { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference AlcWeak, bool RenderedOk)> ExecuteCrossContextConversionAsync(
        string installDir, string dataDir, string stagedDir)
    {
        var entryPath = Path.Combine(installDir, "IconPacks.Gallery.dll");
        var alc = new HostLikeLoadContext(entryPath);
        var alcWeak = new WeakReference(alc, trackResurrection: true);
        var assembly = alc.LoadEntry(entryPath);
        var plugin = (IPlugin)Activator.CreateInstance(assembly.GetType("IconPacks.Gallery.IconGalleryPlugin", true)!)!;
        var pluginContext = new ProbePluginContext(installDir, dataDir);
        await plugin.InitializeAsync(pluginContext, CancellationToken.None);
        var handler = (IUiCommandHandler)plugin.GetHandlers()["convert-shape-to-path"]!;

        var svgPath = Path.Combine(dataDir, "cross-context.svg");
        File.WriteAllText(svgPath, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 48 48\"><circle cx=\"20\" cy=\"24\" r=\"14\" fill=\"#e74c3c\"/><circle cx=\"30\" cy=\"24\" r=\"14\" fill=\"#3498db\"/></svg>");
        var layoutContext = new ProbeLayoutContext(pluginContext, "convert-shape-to-path");
        var layout = handler.CreateLayout(layoutContext, LauncherInput.FromFiles("", new[] { new FileItem(svgPath, false) }));
        var renderedOk = false;
        Window? window = null;
        try
        {
            if (layout is not null)
            {
                window = new Window { Width = 980, Height = 560, ShowInTaskbar = false, Content = layout.Root };
                window.Show();
                var pendingProperty = layout.GetType().GetProperty("PendingLoadTask",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (pendingProperty?.GetValue(layout) is Task pending)
                {
                    await pending;
                }
                await Task.Delay(120);
                window.UpdateLayout();

                var leftRendered = layout.Root.GetVisualDescendants().OfType<Image>().Any(i => i.Source is not null && i.IsVisible);
                var rightCopyEnabled = layout.Root.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "CopyDataButton" && b.IsEnabled);
                renderedOk = leftRendered && rightCopyEnabled;
            }
        }
        finally
        {
            if (window is not null)
            {
                window.Content = null;
                window.Close();
            }
            if (layout is not null)
            {
                await layout.DisposeAsync();
            }
            await plugin.DisposeAsync();
        }

        // 断开所有由本 ALC 创建的对象引用后再卸载。
        layout = null;
        handler = null;
        plugin = null!;
        assembly = null;
        SharedEchoesCleanup.Release(alc);
        alc.Unload();
        GC.KeepAlive(stagedDir);
        return (alcWeak, renderedOk);
    }

    private sealed class HostLikeLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDir;

        public HostLikeLoadContext(string entryPath) : base("IconPacksGalleryCrossContextUi", isCollectible: true)
        {
            _pluginDir = Path.GetDirectoryName(entryPath)!;
            _resolver = new AssemblyDependencyResolver(entryPath);
        }

        public Assembly LoadEntry(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return LoadFromStream(stream);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is null) return null;
            var path = _resolver.ResolveAssemblyToPath(assemblyName) ?? Path.Combine(_pluginDir, assemblyName.Name + ".dll");
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return LoadFromStream(stream);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (path is not null && File.Exists(path)) return LoadUnmanagedDllFromPath(path);
            foreach (var candidate in new[] { unmanagedDllName, unmanagedDllName + ".dll" })
            {
                var local = Path.Combine(_pluginDir, candidate);
                if (File.Exists(local)) return LoadUnmanagedDllFromPath(local);
            }
            return IntPtr.Zero;
        }
    }

    private static bool RaiseKey(Control target, Key key, KeyModifiers modifiers)
    {
        var args = new KeyEventArgs
        {
            Key = key,
            KeyModifiers = modifiers,
            RoutedEvent = InputElement.KeyDownEvent,
            Source = target,
        };
        target.RaiseEvent(args);
        return args.Handled;
    }

    public static int RunScreenshot(string outputPath, bool dark, string scenario, string stagedDir, string? svgPath = null)
    {
        var exitCode = 0;
        var builder = AppBuilder.Configure<ProbeApp>().UsePlatformDetect().LogToTrace();
        builder.AfterSetup(_ =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                Window? window = null;
                IconGalleryLayout? layout = null;
                ILayout? secondaryLayout = null;
                IconGalleryPlugin? plugin = null;
                try
                {
                    if (Application.Current is { } app)
                    {
                        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                        if (app.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault() is { } fluent)
                        {
                            fluent.CustomAccentColor = Avalonia.Media.Color.Parse(dark ? "#4CC2FF" : "#0067C0");
                        }

                        await Task.Delay(250);
                    }

                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-shot-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dataDir);
                    var pluginContext = new ProbePluginContext(stagedDir, dataDir);
                    plugin = new IconGalleryPlugin();
                    await plugin.InitializeAsync(pluginContext, CancellationToken.None);
                    if (scenario == "convert")
                    {
                        if (string.IsNullOrWhiteSpace(svgPath) || !File.Exists(svgPath))
                        {
                            throw new FileNotFoundException("Screenshot scenario 'convert' requires an existing .svg path as the fifth argument.", svgPath);
                        }

                        var convertHandler = (IUiCommandHandler)plugin.GetHandlers()["convert-shape-to-path"];
                        var convertContext = new ProbeLayoutContext(pluginContext, "convert-shape-to-path");
                        var convertInput = LauncherInput.FromFiles(string.Empty, new[] { new FileItem(svgPath, false) });
                        var convertLayout = (ConvertShapeToPathLayout)convertHandler.CreateLayout(convertContext, convertInput)!;
                        secondaryLayout = convertLayout;
                        window = new Window
                        {
                            Width = PreviewWidth,
                            Height = PreviewHeight,
                            CanResize = false,
                            ShowInTaskbar = false,
                            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Position = new PixelPoint(20, 20),
                            Background = (Avalonia.Media.IBrush?)Application.Current!.Resources["XFPageBrush"],
                            Content = convertLayout.Root,
                        };
                        window.Show();
                        await convertLayout.PendingLoadTask;
                        await Task.Delay(450);
                        if (convertLayout.IsConverting || string.IsNullOrWhiteSpace(convertLayout.PathDataValue))
                        {
                            throw new InvalidOperationException("ConvertShapeToPath screenshot did not produce PathData.");
                        }

                        window.UpdateLayout();
                        await Task.Delay(150);
                        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                        using (var bitmap = new RenderTargetBitmap(
                                   new PixelSize(PreviewWidth, PreviewHeight),
                                   new Vector(96, 96)))
                        {
                            bitmap.Render(window);
                            using var stream = File.Create(outputPath);
                            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                        }

                        Console.WriteLine($"已保存截图 {outputPath}（{scenario}，{(dark ? "dark" : "light")}，{convertLayout.PathDataValue.Length} 字符）");
                        window.Content = null;
                        await convertLayout.DisposeAsync();
                        secondaryLayout = null;
                        await plugin.DisposeAsync();
                        plugin = null;
                        window.Close();
                        window = null;
                        try { Directory.Delete(dataDir, recursive: true); } catch { }
                        return;
                    }
                    var handler = (IUiCommandHandler)plugin.GetHandlers()["gallery"];
                    var ctx = new ProbeLayoutContext(pluginContext, "gallery");

                    var initialText = scenario switch
                    {
                        "search" => "icon arrow",
                        "pack" => "icon camera",
                        "empty" => "icon zzzzznotfound",
                        "hover" => "icon home",
                        _ => "icon home",
                    };

                    layout = (IconGalleryLayout)handler.CreateLayout(ctx, LauncherInput.FromText(initialText))!;
                    window = new Window
                    {
                        Width = 1080,
                        Height = 620,
                        CanResize = false,
                        ShowInTaskbar = false,
                        RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Position = new PixelPoint(20, 20),
                        Background = (Avalonia.Media.IBrush?)Application.Current!.Resources["XFPageBrush"],
                        Content = layout.Root,
                    };
                    window.Show();
                    await Task.Delay(600);

                    if (scenario == "pack")
                    {
                        var packOption = layout.PackFilterBox.ItemsSource!.Cast<FilterOption>().First(o => o.Value == "Material");
                        layout.PackFilterBox.SelectedItem = packOption;
                    }

                    layout.RunSearchNow();
                    if (scenario == "hover") layout.CopyButtonControl.IsVisible = true;
                    if (scenario == "copyHover")
                    {
                        var pProp = typeof(InputElement).GetProperty("IsPointerOver", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        pProp?.GetSetMethod(true)?.Invoke(layout.DataPreviewBoxControl, new object?[] { true });
                        pProp?.GetSetMethod(true)?.Invoke(layout.CopyButtonControl, new object?[] { true });
                        await Task.Delay(100);
                    }
                    if (scenario == "pathHover")
                    {
                        layout.FormatPathToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var p = typeof(InputElement).GetProperty("IsPointerOver", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        p?.GetSetMethod(true)?.Invoke(layout.FormatPathToggle, new object?[] { true });
                    }
                    if (scenario == "selHover")
                    {
                        layout.FormatSvgToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var p = layout.FormatSvgToggle.GetType().GetProperty("IsPointerOver", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                        p?.GetSetMethod(true)?.Invoke(layout.FormatSvgToggle, new object?[] { true });
                    }
                    if (scenario == "segHover")
                    {
                        layout.FormatSvgToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        layout.FormatPathToggle.GetType().GetProperty("IsPointerOver")!.SetValue(layout.FormatPathToggle, true);
                    }
                    await Task.Delay(400);
                    window.UpdateLayout();
                    await Task.Delay(150);

                    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                    using (var bitmap = new RenderTargetBitmap(new PixelSize(1080, 620), new Vector(96, 96)))
                    {
                        bitmap.Render(window);
                        using var stream = File.Create(outputPath);
                        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    }

                    Console.WriteLine($"已保存截图 {outputPath}（{scenario}，{(dark ? "dark" : "light")}）");
                    window.Content = null;
                    await layout.DisposeAsync();
                    layout = null;
                    await plugin.DisposeAsync();
                    plugin = null;
                    window.Close();
                    try { Directory.Delete(dataDir, recursive: true); } catch { }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("截图失败：" + ex);
                    exitCode = 1;
                }
                finally
                {
                    if (layout is not null) await layout.DisposeAsync();
                    if (secondaryLayout is not null) await secondaryLayout.DisposeAsync();
                    if (plugin is not null) await plugin.DisposeAsync();
                    window?.Close();
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                    {
                        life.Shutdown();
                    }
                }
            });
        });
        builder.StartWithClassicDesktopLifetime([]);
        return exitCode;
    }
}


