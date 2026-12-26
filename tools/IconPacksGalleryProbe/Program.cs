using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Media;
using IconPacks.Tags;
using IconPacks.Gallery;
using IconPacks.Gallery.Services;
using XTools.Contracts;

namespace IconPacksGalleryProbe;

internal static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var stagedDir = Path.Combine(repoRoot, "plugins", "iconpacks-gallery");

        if (args.Length > 0 && args[0] == "--screenshot")
        {
            var output = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(AppContext.BaseDirectory, "screenshot.png");
            var dark = !(args.Length > 2 && args[2].Equals("light", StringComparison.OrdinalIgnoreCase));
            var scenario = args.Length > 3 ? args[3] : "default";
            var svgPath = args.Length > 4 ? Path.GetFullPath(args[4]) : null;
            return UiTests.RunScreenshot(output, dark, scenario, stagedDir, svgPath);
        }

        return UiTests.RunAllTests(stagedDir);
    }

    public static void RunNonUiTests(TestRunner runner, string stagedDir)
    {
        RunManifestAndIsolatedLoadTests(runner, stagedDir);
        RunServiceAndExportTests(runner, stagedDir);
    }

    private static void RunManifestAndIsolatedLoadTests(TestRunner runner, string stagedDir)
    {
        Console.WriteLine("\n== 清单与隔离 AssemblyLoadContext 加载/卸载测试 ==");
        runner.Check("分发目录存在", Directory.Exists(stagedDir), stagedDir);
        var manifestPath = Path.Combine(stagedDir, "plugin.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;
        runner.Check("清单 id=iconpacks-gallery", root.GetProperty("id").GetString() == "iconpacks-gallery");
        runner.Check("清单 contractVersion 与宿主一致", root.GetProperty("contractVersion").GetString() == ContractVersion.Current);
        runner.Check("清单 name=IconPacks.Gallery、zh.name=图标库画廊",
            root.GetProperty("name").GetString() == "IconPacks.Gallery"
            && root.GetProperty("locales").GetProperty("zh").GetProperty("name").GetString() == "图标库画廊");
        runner.Check("entryAssembly=IconPacks.Gallery.dll", root.GetProperty("entryAssembly").GetString() == "IconPacks.Gallery.dll");
        runner.Check("entryType=IconPacks.Gallery.IconGalleryPlugin", root.GetProperty("entryType").GetString() == "IconPacks.Gallery.IconGalleryPlugin");
        var commands = root.GetProperty("commands").EnumerateArray().ToList();
        var galleryCmd = commands.FirstOrDefault(c => c.GetProperty("id").GetString() == "gallery");
        var convertCmd = commands.FirstOrDefault(c => c.GetProperty("id").GetString() == "convert-shape-to-path");
        runner.Check("gallery 命令中文名=图标库画廊",
            galleryCmd.ValueKind == JsonValueKind.Object
            && galleryCmd.GetProperty("locales").GetProperty("zh").GetProperty("name").GetString() == "图标库画廊"
            && galleryCmd.GetProperty("locales").GetProperty("zh").GetProperty("description").GetString()!.StartsWith("打开图标库画廊", StringComparison.Ordinal));
        var baseKeywords = convertCmd.GetProperty("match").GetProperty("keywords").EnumerateArray().Select(e => e.GetString()).ToArray();
        var zhKeywords = convertCmd.GetProperty("locales").GetProperty("zh").GetProperty("keywords").EnumerateArray().Select(e => e.GetString()).ToArray();
        var inputTypeNames = convertCmd.GetProperty("match").GetProperty("inputTypes").EnumerateArray().Select(e => e.GetString()).ToArray();
        runner.Check("清单包含 convert-shape-to-path UI 命令（text+file、svg 扩展、名称 convertShapetoPath）",
            commands.Count == 2
            && convertCmd.ValueKind == JsonValueKind.Object
            && convertCmd.GetProperty("name").GetString() == "convertShapetoPath"
            && convertCmd.GetProperty("returnType").GetString() == "ui"
            && inputTypeNames.Length == 2
            && inputTypeNames.Contains("text") && inputTypeNames.Contains("file")
            && convertCmd.GetProperty("match").GetProperty("fileExtensions")[0].GetString() == "svg"
            && File.Exists(Path.Combine(stagedDir, convertCmd.GetProperty("icon").GetString()!))
            && File.Exists(Path.Combine(stagedDir, "svg_union.dll")));
        var bilingual = new[] { "convertShapetoPath", "svg to path", "转换SVG", "SVG转路径", "SVG转Path" };
        runner.Check("中英文 keywords 均配置双语词且不超过 5 个上限",
            baseKeywords.Length <= 5 && zhKeywords.Length <= 5
            && bilingual.All(k => baseKeywords.Contains(k)) && bilingual.All(k => zhKeywords.Contains(k)));

        var installDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-probe-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(installDir);
        foreach (var file in Directory.GetFiles(stagedDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(stagedDir, file);
            var dest = Path.Combine(installDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }

        var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);

        var (pluginWeak, assemblyWeak, alcWeak, unlockedOk) = RunAndUnloadIsolated(installDir, dataDir, runner);

        for (var i = 0; i < 50 && (pluginWeak.IsAlive || assemblyWeak.IsAlive || alcWeak.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Thread.Sleep(25);
        }

        runner.Check("卸载后插件实例可回收", !pluginWeak.IsAlive);
        runner.Check("卸载后插件入口程序集可回收", !assemblyWeak.IsAlive);
        runner.Check("卸载后隔离 AssemblyLoadContext 可回收（含 IconPacks 私有依赖）", !alcWeak.IsAlive);
        runner.Check("卸载后文件未被锁定（内存流加载）", unlockedOk);

        try { if (Directory.Exists(installDir)) Directory.Delete(installDir, true); } catch { }
        try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); } catch { }
    }

    private static (WeakReference plugin, WeakReference assembly, WeakReference alc, bool unlocked) RunAndUnloadIsolated(string installDir, string dataDir, TestRunner runner)
    {
        var entryPath = Path.Combine(installDir, "IconPacks.Gallery.dll");
        var alc = new IsolatedPluginLoadContext(entryPath);
        var alcWeak = new WeakReference(alc, trackResurrection: true);
        ExecuteIsolated(alc, entryPath, installDir, dataDir, runner, out var pluginWeak, out var assemblyWeak);
        SharedEchoesCleanup.Release(alc);
        alc.Unload();

        var unlocked = true;
        foreach (var probeFile in new[] { "IconPacks.Gallery.dll", "IconPacks.Tabler.dll", "IconPacks.Tags.dll", "IconPacks.Gallery.Localization.dll", "svg_union.dll" })
        {
            try
            {
                var full = Path.Combine(installDir, probeFile);
                using var fs = new FileStream(full, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex)
            {
                unlocked = false;
                Console.WriteLine($"  文件仍被锁定 {probeFile}: {ex.GetType().Name}");
            }
        }

        alc = null!;
        return (pluginWeak, assemblyWeak, alcWeak, unlocked);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ExecuteIsolated(AssemblyLoadContext alc, string entryPath, string installDir, string dataDir, TestRunner runner, out WeakReference pluginWeak, out WeakReference assemblyWeak)
    {
        var assembly = ((IsolatedPluginLoadContext)alc).LoadEntry(entryPath);
        assemblyWeak = new WeakReference(assembly, trackResurrection: true);
        var type = assembly.GetType("IconPacks.Gallery.IconGalleryPlugin", throwOnError: true)!;
        var plugin = (IPlugin)Activator.CreateInstance(type)!;
        pluginWeak = new WeakReference(plugin, trackResurrection: true);

        var context = new ProbePluginContext(installDir, dataDir);
        plugin.InitializeAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();
        var handlerOk = handlers.Count == 2
            && handlers.TryGetValue("gallery", out var handler) && handler is IUiCommandHandler
            && handlers.TryGetValue("convert-shape-to-path", out var convertHandler) && convertHandler is IUiCommandHandler;
        runner.Check("隔离环境初始化并返回 gallery 与 convert-shape-to-path IUiCommandHandler", handlerOk);

        if (handlers["gallery"] is IInputMatcher matcher)
        {
            var canMatch = matcher.CanMatch(LauncherInput.FromText("icon arrow"));
            if (!canMatch) throw new InvalidOperationException("CanMatch 异常。");
        }

        var tagsLoaded = alc.LoadFromAssemblyName(new AssemblyName("IconPacks.Tags"));
        var lucideLoaded = alc.LoadFromAssemblyName(new AssemblyName("IconPacks.Lucide"));
        runner.Check("隔离 ALC 加载私有 IconPacks.Tags 与 IconPacks.Lucide",
            AssemblyLoadContext.GetLoadContext(tagsLoaded) == alc && AssemblyLoadContext.GetLoadContext(lucideLoaded) == alc);

        Directory.CreateDirectory(dataDir);
        var isolatedSvg = Path.Combine(dataDir, "isolated-sample.svg");
        File.WriteAllText(isolatedSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><rect x=\"2\" y=\"2\" width=\"14\" height=\"14\"/><circle cx=\"15\" cy=\"15\" r=\"7\"/></svg>");
        var converterType = type.Assembly.GetType("IconPacks.Gallery.Services.SvgUnionConverter", throwOnError: true)!;
        var isolatedConverter = Activator.CreateInstance(converterType, new object?[] { installDir })!;
        var convertMethod = converterType.GetMethod("ConvertFile", BindingFlags.Public | BindingFlags.Instance)!;
        string? isolatedD;
        try
        {
            isolatedD = (string?)Task.Run(() => convertMethod.Invoke(isolatedConverter, new object[] { isolatedSvg })).GetAwaiter().GetResult();
        }
        finally
        {
            ((IDisposable)isolatedConverter).Dispose();
        }
        runner.Check("隔离 ALC 通过插件根目录 svg_union.dll 完成原生转换",
            !string.IsNullOrWhiteSpace(isolatedD) && isolatedD.StartsWith("M", StringComparison.Ordinal));

        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
        plugin = null!;
        handler = null;
        handlers = null!;
        context = null!;
        assembly = null!;
        tagsLoaded = null!;
        lucideLoaded = null!;
    }

    private sealed class IsolatedPluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDir;

        public IsolatedPluginLoadContext(string entryPath) : base("IconPacksGalleryProbeIsolated", isCollectible: true)
        {
            _pluginDir = Path.GetDirectoryName(entryPath)!;
            _resolver = new AssemblyDependencyResolver(entryPath);
        }


        public Assembly LoadEntry(string path)
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return LoadFromStream(stream);
        }
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is null) return null;
            var path = _resolver.ResolveAssemblyToPath(assemblyName) ?? Path.Combine(_pluginDir, assemblyName.Name + ".dll");
            if (!File.Exists(path)) return null;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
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
    private static void RunServiceAndExportTests(TestRunner runner, string stagedDir)
    {
        Console.WriteLine("\n== IconPacks.Tags 搜索一致性与 SVG / Path 导出测试 ==");
        var pluginContext = new ProbePluginContext("x", Path.GetTempPath());
        var service = new IconCatalogService(pluginContext);
        runner.Check("图标总数超过 37000", service.TotalCount > 37000, service.TotalCount.ToString());
        runner.Check("包含 10 个图标库", service.Packs.Count == 10);
        runner.Check("默认导出格式为 Path 且显式保存的 SVG 仍可识别",
            service.DefaultFormat == IconExportFormat.Path
            && IconExportFormats.ParseFormatId("svg") == IconExportFormat.Svg
            && IconExportFormats.ParseFormatId("path") == IconExportFormat.Path);
        runner.Check("Material 有 5 种样式", service.GetVariants("Material").Count == 5);
        runner.Check("MaterialCommunity 有 Regular 样式", service.GetVariants("MaterialCommunity").SequenceEqual(new[] { "Regular" }));

        var serviceResults = service.Search("home", null, null, IconSearchField.All).Select(i => i.QualifiedName).ToArray();
        var nativeResults = IconPacksTags.Search("home", new IconSearchOptions { Fields = IconSearchField.All, Limit = 0 }).Select(r => r.Icon.QualifiedName).ToArray();
        runner.Check("名称+标签搜索完全透传 IconPacks.Tags（顺序与集合一致）", serviceResults.SequenceEqual(nativeResults), $"{serviceResults.Length} vs {nativeResults.Length}");

        foreach (var (scope, field) in new[] { ("Name", IconSearchField.Name), ("Tag", IconSearchField.Tag) })
        {
            var ours = service.Search("arrow down", null, null, field).Select(i => i.QualifiedName).ToArray();
            var native = IconPacksTags.Search("arrow down", new IconSearchOptions { Fields = field, Limit = 0 }).Select(r => r.Icon.QualifiedName).ToArray();
            runner.Check($"搜索范围 {scope} 与 IconPacks.Tags 完全一致", ours.SequenceEqual(native), $"{ours.Length} vs {native.Length}");
        }

        foreach (var query in new[] { "home", "user", "car", "file" })
        {
            var first = service.Search(query, null, null, IconSearchField.All).FirstOrDefault();
            runner.Check($"精确名称 {query} 优先于标签和部分名称匹配",
                string.Equals(first?.Name, query, StringComparison.OrdinalIgnoreCase), first?.QualifiedName);
        }

        var lucide = service.Search("home", "Lucide", null, IconSearchField.All);
        runner.Check("按图标库筛选 Lucide 全部命中", lucide.Count > 0 && lucide.All(i => i.Pack == "Lucide"));
        var tablerOutline = service.Search("close", "Tabler", "Outline", IconSearchField.All);
        runner.Check("按图标库+样式筛选 Tabler Outline 全部命中", tablerOutline.Count > 0 && tablerOutline.All(i => i.Pack == "Tabler" && i.Variant == "Outline"));
        runner.Check("无结果查询返回空列表", service.Search("zzzznonexistenticonquery", null, null, IconSearchField.All).Count == 0);


        var faIcon = service.Search("arrow", "FontAwesome", "Solid", IconSearchField.All).First();
        var faViewBoxPrefix = "M0 0zM640 640z";
        var faCleanPath = faIcon.PathData.StartsWith(faViewBoxPrefix, StringComparison.Ordinal)
            ? faIcon.PathData[faViewBoxPrefix.Length..]
            : string.Empty;
        var svg = IconExportFormats.Export(faIcon, IconExportFormat.Svg, "#0067C0");
        var xml = XDocument.Parse(svg);
        var root = xml.Root!;
        var pathEl = root.Elements().FirstOrDefault(e => e.Name.LocalName == "path");
        runner.Check("SVG 导出使用 PathData 中的 viewBox 且 d 不含 viewBox 前缀",
            root.Name.LocalName == "svg"
            && root.Name.NamespaceName == "http://www.w3.org/2000/svg"
            && root.Attribute("viewBox")?.Value == "0 0 640 640"
            && pathEl is not null
            && pathEl.Attribute("d")?.Value == faCleanPath
            && faCleanPath.Length > 20
            && pathEl.Attribute("fill")?.Value == "#0067C0",
            svg.Substring(0, Math.Min(200, svg.Length)));

        var pathData = IconExportFormats.Export(faIcon, IconExportFormat.Path, "#0067C0");
        var pathGeometry = Geometry.Parse(pathData);
        runner.Check("Path 导出保留原始画布边界和完整路径",
            pathData == faIcon.PathData && pathData.StartsWith(faViewBoxPrefix, StringComparison.Ordinal)
            && pathGeometry.Bounds.Width == 640 && pathGeometry.Bounds.Height == 640);

        var fluentWideIcon = IconPacksTags.Catalog.Icons.First(icon =>
            icon.PathData.StartsWith("M0 0zM20 21z", StringComparison.Ordinal));
        var fluentSvg = XDocument.Parse(IconExportFormats.Export(fluentWideIcon, IconExportFormat.Svg, "#0067C0"));
        var fluentRoot = fluentSvg.Root!;
        runner.Check("非 24 方形 viewBox 原样写入 SVG viewBox",
            fluentRoot.Attribute("viewBox")?.Value == "0 0 20 21"
            && fluentRoot.Attribute("width")?.Value == "24"
            && fluentRoot.Attribute("height")?.Value == "25.2"
            && fluentRoot.Elements().First(e => e.Name.LocalName == "path").Attribute("d")?.Value.StartsWith("M", StringComparison.Ordinal) == true);

        runner.Check("导出枚举只有 SVG 和 Path 两项", Enum.GetNames<IconExportFormat>().Length == 2);

        var badExport = IconPacksTags.Catalog.Icons.FirstOrDefault(icon =>
        {
            var parts = icon.PathData.Split('z', 3);
            if (parts.Length != 3 || parts[0] != "M0 0" || !parts[1].StartsWith('M'))
                return true;
            var exportedPath = IconExportFormats.Export(icon, IconExportFormat.Path, "#0067C0");
            var exported = XElement.Parse(IconExportFormats.Export(icon, IconExportFormat.Svg, "#0067C0"));
            return exportedPath != icon.PathData || parts[2].Length == 0
                || exported.Attribute("viewBox")?.Value != "0 0 " + parts[1][1..]
                || exported.Elements().Single().Attribute("d")?.Value != parts[2];
        });
        runner.Check($"全部 {service.TotalCount} 个图标导出的画布与路径均对应原始数据",
            badExport is null, badExport?.QualifiedName);

        var sampleIcons = service.Packs.Select(pk => service.Search(null, pk, null, IconSearchField.All).First()).ToList();
        var icon1 = sampleIcons[0].QualifiedName;
        var icon2 = sampleIcons[1].QualifiedName;
        service.ToggleFavorite(icon1);
        service.ToggleFavorite(icon2);
        service.RecordExported(icon1);
        service.SetDefaultFormat(IconExportFormat.Path);
        var service2 = new IconCatalogService(pluginContext);
        runner.Check("收藏写入 IPluginStorage 后可被新实例读取", service2.IsFavorite(icon1) && service2.IsFavorite(icon2));
        runner.Check("最近记录按最近顺序持久化", service2.Recents.FirstOrDefault() == icon1);
        runner.Check("默认导出格式持久化", service2.DefaultFormat == IconExportFormat.Path);

        var plugin = new IconGalleryPlugin();
        plugin.InitializeAsync(pluginContext, CancellationToken.None).GetAwaiter().GetResult();
        var handler = plugin.GetHandlers()["gallery"];
        runner.Check("gallery 实现 IUiCommandHandler", handler is IUiCommandHandler);
        var inputMatcher = (IInputMatcher)handler;
        runner.Check("CanMatch 匹配 icon / 图标 / iconpacks 加关键词，忽略无关文本",
            inputMatcher.CanMatch(LauncherInput.FromText("icon arrow"))
            && inputMatcher.CanMatch(LauncherInput.FromText("图标 home"))
            && !inputMatcher.CanMatch(LauncherInput.FromText("chrome browser"))
            && !inputMatcher.CanMatch(LauncherInput.FromText("iconography-extra")));

        var ui = (IUiCommandHandler)handler;
        var ctx = new ProbeLayoutContext(pluginContext, "gallery");
        var l1 = ui.CreateLayout(ctx, LauncherInput.FromText("icon arrow down")) as IconPacks.Gallery.Views.IconGalleryLayout;
        var l2 = ui.CreateLayout(ctx, LauncherInput.FromText("home")) as IconPacks.Gallery.Views.IconGalleryLayout;
        runner.Check("CreateLayout 从 icon arrow down 提取预填词 arrow down，无前缀输入不预填",
            l1 is { SearchBox.Text: "arrow down" } && l2 is { SearchBox.Text: "" });
        l1?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        l2?.DisposeAsync().AsTask().GetAwaiter().GetResult();

        Console.WriteLine("\n== svg_union 转换服务与 convertShapetoPath 输入匹配测试 ==");
        var sampleDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-svg-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sampleDir);
        var sampleSvgPath = Path.Combine(sampleDir, "sample.svg");
        File.WriteAllText(sampleSvgPath, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"10 20 100 80\"><rect x=\"20\" y=\"30\" width=\"40\" height=\"40\" fill=\"#d13438\"/><circle cx=\"65\" cy=\"50\" r=\"22\" fill=\"#0067c0\"/></svg>");
        using var converter = new SvgUnionConverter(stagedDir);
        var convertedD = converter.ConvertFile(sampleSvgPath);
        runner.Check("svg_union 将 rect+circle 合并为合法单条 PathData",
            convertedD.StartsWith("M10 20zM110 100zM", StringComparison.Ordinal) && !convertedD.Contains("<svg", StringComparison.Ordinal)
            && Geometry.Parse(convertedD).Bounds == new Avalonia.Rect(10, 20, 100, 80), convertedD[..Math.Min(80, convertedD.Length)]);
        var vb = SvgViewBox.TryRead(sampleSvgPath);
        runner.Check("读取原 SVG viewBox 用于右侧坐标系对齐", vb is { MinX: 10, MinY: 20, Width: 100, Height: 80 });
        runner.Check("Svg.Skia 渲染原始 SVG 为有效 PNG", SvgPreviewRenderer.RenderPng(sampleSvgPath, 256) is { Length: > 100 });

        var boundsPath = Path.Combine(sampleDir, "canvas.svg");
        File.WriteAllText(boundsPath, "<svg xmlns='http://www.w3.org/2000/svg' viewBox='-5.5,-2.25,20,12.5'><rect width='4' height='3'/></svg>");
        var fractional = converter.ConvertFile(boundsPath);
        runner.Check("负数及小数 viewBox 按最小和最大坐标写入 Path",
            fractional.StartsWith("M-5.5 -2.25zM14.5 10.25zM", StringComparison.Ordinal)
            && Geometry.Parse(fractional).Bounds == new Avalonia.Rect(-5.5, -2.25, 20, 12.5), fractional);

        File.WriteAllText(boundsPath, "<svg xmlns='http://www.w3.org/2000/svg' width='60' height='40'><rect x='5' y='6' width='4' height='3'/></svg>");
        var sizeOnly = converter.ConvertWithViewBox(boundsPath);
        runner.Check("没有 viewBox 时宽高只用于预览，Path 不添加画布标记",
            sizeOnly.ViewBox is { Width: 60, Height: 40 }
            && Geometry.Parse(sizeOnly.PathData).Bounds == new Avalonia.Rect(5, 6, 4, 3), sizeOnly.PathData);

        var invalidPath = Path.Combine(sampleDir, "invalid-content.svg");
        foreach (var (content, expected) in new[]
        {
            ("", 4),
            ("<text>Hi</text>", 5),
            ("<rect width='4' height='8'/><text>Hi</text>", 5),
        })
        {
            File.WriteAllText(invalidPath, $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'>{content}</svg>");
            var code = 0;
            try { converter.ConvertFile(invalidPath); }
            catch (SvgUnionException error) { code = error.ErrorCode; }
            runner.Check($"svg_union 对 [{content}] 返回错误码 {expected}", code == expected, $"actual={code}");
        }

        var allHandlers = plugin.GetHandlers();
        var convertHandler = allHandlers["convert-shape-to-path"];
        runner.Check("GetHandlers 同时包含 gallery 与 convert-shape-to-path 且均实现 IUiCommandHandler",
            allHandlers.Count == 2 && allHandlers["gallery"] is IUiCommandHandler && convertHandler is IUiCommandHandler);
        var convertMatcher = (IInputMatcher)convertHandler;
        var svgFileInput = LauncherInput.FromFiles(string.Empty, new[] { new FileItem(sampleSvgPath, false) });
        runner.Check("转换命令匹配 .svg 文件项与中英文关键词，忽略无关文本/PNG/目录",
            convertMatcher.CanMatch(svgFileInput)
            && convertMatcher.CanMatch(LauncherInput.FromText("convertShapetoPath"))
            && convertMatcher.CanMatch(LauncherInput.FromText("SVG转路径"))
            && convertMatcher.CanMatch(LauncherInput.FromText("svg to path"))
            && !convertMatcher.CanMatch(LauncherInput.FromText("chrome browser"))
            && !convertMatcher.CanMatch(LauncherInput.FromFiles(string.Empty, new[] { new FileItem(Path.Combine(sampleDir, "a.png"), false) }))
            && !convertMatcher.CanMatch(LauncherInput.FromFiles(string.Empty, new[] { new FileItem(sampleDir, true) })));
        var convertCtx = new ProbeLayoutContext(pluginContext, "convert-shape-to-path");
        var convertUi = (IUiCommandHandler)convertHandler;
        var keywordLayout = convertUi.CreateLayout(convertCtx, LauncherInput.FromText("SVG转路径")) as IconPacks.Gallery.Views.ConvertShapeToPathLayout;
        runner.Check("中英文关键词无文件激活时打开带空状态的转换面板",
            keywordLayout is { SourceFilePath: null, IsConverting: false, PathDataValue: "" });
        keywordLayout?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        try { Directory.Delete(sampleDir, true); } catch { }

        plugin.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

}
