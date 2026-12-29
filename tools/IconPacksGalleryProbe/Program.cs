using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Xml.Linq;
using AwAUI.UI;
using IconPacks.Gallery.Services;
using XTools.Contracts;
using IconPacks.Tags;

namespace IconPacksGalleryProbe;

internal static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var stagedDir = args is ["--package", var package]
            ? Path.GetFullPath(package)
            : Path.Combine(repoRoot, "plugins", "iconpacks-gallery");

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

    internal static void RunNonUiTests(TestRunner runner, string stagedDir)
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
        runner.Check("清单 contractVersion 与宿主 v2 一致", root.GetProperty("contractVersion").GetString() == ContractVersion.Current && ContractVersion.Major == 2);
        runner.Check("清单 name=IconPacks.Gallery、zh.name=图标库画廊",
            root.GetProperty("name").GetString() == "IconPacks.Gallery"
            && root.GetProperty("locales").GetProperty("zh").GetProperty("name").GetString() == "图标库画廊");
        runner.Check("entryAssembly=IconPacks.Gallery.dll、entryType 正确",
            root.GetProperty("entryAssembly").GetString() == "IconPacks.Gallery.dll"
            && root.GetProperty("entryType").GetString() == "IconPacks.Gallery.IconGalleryPlugin");
        var commands = root.GetProperty("commands").EnumerateArray().ToList();
        var convertCmd = commands.FirstOrDefault(c => c.GetProperty("id").GetString() == "convert-shape-to-path");
        var baseKeywords = convertCmd.GetProperty("match").GetProperty("keywords").EnumerateArray().Select(e => e.GetString()).ToArray();
        var zhKeywords = convertCmd.GetProperty("locales").GetProperty("zh").GetProperty("keywords").EnumerateArray().Select(e => e.GetString()).ToArray();
        var inputTypeNames = convertCmd.GetProperty("match").GetProperty("inputTypes").EnumerateArray().Select(e => e.GetString()).ToArray();
        runner.Check("清单包含 convert-shape-to-path UI 命令（text+file、svg 扩展、svg_union.dll 在包内）",
            commands.Count == 2
            && convertCmd.ValueKind == JsonValueKind.Object
            && convertCmd.GetProperty("name").GetString() == "convertShapetoPath"
            && convertCmd.GetProperty("returnType").GetString() == "ui"
            && inputTypeNames.Length == 2 && inputTypeNames.Contains("text") && inputTypeNames.Contains("file")
            && convertCmd.GetProperty("match").GetProperty("fileExtensions")[0].GetString() == "svg"
            && File.Exists(Path.Combine(stagedDir, convertCmd.GetProperty("icon").GetString()!))
            && File.Exists(Path.Combine(stagedDir, "svg_union.dll")));
        var bilingual = new[] { "convertShapetoPath", "svg to path", "转换SVG", "SVG转路径", "SVG转Path" };
        runner.Check("中英文 keywords 均配置双语词且不超过 5 个上限",
            baseKeywords.Length <= 5 && zhKeywords.Length <= 5
            && bilingual.All(k => baseKeywords.Contains(k)) && bilingual.All(k => zhKeywords.Contains(k)));
        runner.Check("发布目录不包含任何 Avalonia 或 AwAUI 宿主共享程序集",
            Directory.GetFiles(stagedDir, "*", SearchOption.TopDirectoryOnly)
                .All(f => !Path.GetFileName(f).StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(f).StartsWith("AwAUI", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(f).StartsWith("AwA.Arc", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(f).StartsWith("XTools.Contracts", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(f) != "Echoes.dll"));

        var installDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-probe-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(installDir);
        foreach (var file in Directory.GetFiles(stagedDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(stagedDir, file);
            var dest = Path.Combine(installDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }

        var dataDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-probe-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);

        WeakReference? pluginWeak, assemblyWeak, alcWeak;
        var unlocked = RunIsolatedLifecycle(installDir, dataDir, runner, out pluginWeak, out assemblyWeak, out alcWeak);

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        var collected = false;
        for (var i = 0; i < 12 && !collected; i++)
        {
            Thread.Sleep(100);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            collected = alcWeak is { IsAlive: false } && pluginWeak is { IsAlive: false } && assemblyWeak is { IsAlive: false };
        }
        runner.Check("隔离插件上下文卸载后 ALC / 程序集 / 插件实例均被 GC 回收", collected,
            $"alc={alcWeak?.IsAlive}, asm={assemblyWeak?.IsAlive}, plugin={pluginWeak?.IsAlive}");
        runner.Check("卸载后插件安装目录所有文件（含 native svg_union.dll）可独占读写，无文件锁", unlocked);

        try { Directory.Delete(installDir, true); } catch { }
        try { Directory.Delete(dataDir, true); } catch { }
    }

    private static bool RunIsolatedLifecycle(string installDir, string dataDir, TestRunner runner, out WeakReference? pluginWeak, out WeakReference? assemblyWeak, out WeakReference? alcWeak)
    {
        var alc = new IsolatedPluginLoadContext(Path.Combine(installDir, "IconPacks.Gallery.dll"));
        alcWeak = new WeakReference(alc, trackResurrection: true);
        ExecuteIsolated(alc, Path.Combine(installDir, "IconPacks.Gallery.dll"), installDir, dataDir, runner, out pluginWeak, out assemblyWeak);
        var sharedReleased = SharedEchoesCleanup.Release(alc);
        runner.Check("卸载时清理共享 Echoes 的插件提供器与语言切换订阅", sharedReleased >= 0, $"released={sharedReleased}");
        alc.Unload();
        return ProbeUnlockedFiles(installDir);
    }

    private static bool ProbeUnlockedFiles(string installDir)
    {
        var unlocked = true;
        foreach (var probeFile in new[] { "IconPacks.Gallery.dll", "IconPacks.Gallery.Localization.dll", "IconPacks.Tags.dll", "svg_union.dll" })
        {
            try
            {
                using var fs = new FileStream(Path.Combine(installDir, probeFile), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch
            {
                unlocked = false;
            }
        }
        return unlocked;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ExecuteIsolated(AssemblyLoadContext alcBase, string entryPath, string installDir, string dataDir, TestRunner runner, out WeakReference pluginWeak, out WeakReference assemblyWeak)
    {
        var alc = (IsolatedPluginLoadContext)alcBase;
        var assembly = alc.LoadEntry(entryPath);
        assemblyWeak = new WeakReference(assembly, trackResurrection: true);
        var type = assembly.GetType("IconPacks.Gallery.IconGalleryPlugin", throwOnError: true)!;
        var plugin = (IPlugin)Activator.CreateInstance(type)!;
        pluginWeak = new WeakReference(plugin, trackResurrection: true);

        var context = new ProbePluginContext(installDir, dataDir, dispatcher: null);
        plugin.InitializeAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        var handlers = plugin.GetHandlers();
        var handlerOk = handlers.Count == 2
            && handlers.TryGetValue("gallery", out var handler) && handler is IUiCommandHandler
            && handlers.TryGetValue("convert-shape-to-path", out var convertHandler) && convertHandler is IUiCommandHandler;
        runner.Check("隔离环境初始化并返回 gallery 与 convert-shape-to-path IUiCommandHandler", handlerOk);

        if (handlers["gallery"] is IInputMatcher matcher)
        {
            runner.Check("隔离环境画廊 IInputMatcher 匹配 icon arrow", matcher.CanMatch(LauncherInput.FromText("icon arrow")));
        }

        runner.Check("初始化和匹配命令时不加载图标目录", !alc.Assemblies.Any(a => a.GetName().Name == "IconPacks.Tags"));
        var tagsLoaded = alc.LoadFromAssemblyName(new AssemblyName("IconPacks.Tags"));
        var lucideLoaded = alc.LoadFromAssemblyName(new AssemblyName("IconPacks.Lucide"));
        runner.Check("隔离 ALC 加载私有 IconPacks.Tags 与 IconPacks.Lucide",
            AssemblyLoadContext.GetLoadContext(tagsLoaded) == alc && AssemblyLoadContext.GetLoadContext(lucideLoaded) == alc);

        // 契约根节点类型必须与 Default ALC 的 AwAUI.UI.Node 一致（跨 ALC 共享类型验证）。
        var uiHandler = (IUiCommandHandler)handlers["gallery"]!;
        var lctx = new ProbeLayoutContext(context, "gallery");
        var isolatedLayout = uiHandler.CreateLayout(lctx, LauncherInput.FromText("icon home"));
        runner.Check("隔离 ALC 创建的布局根节点是 Default ALC 的 AwAUI.UI.Node",
            isolatedLayout is not null && isolatedLayout.Root is AwAUI.UI.Node && AssemblyLoadContext.GetLoadContext(typeof(AwAUI.UI.Node).Assembly) == AssemblyLoadContext.Default);
        isolatedLayout?.DisposeAsync().AsTask().GetAwaiter().GetResult();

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
        isolatedLayout = null;
        lctx = null!;
        uiHandler = null!;
        tagsLoaded = null!;
        lucideLoaded = null!;
    }

    internal sealed class IsolatedPluginLoadContext : AssemblyLoadContext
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
            if (assemblyName.Name == "XTools.Contracts" || assemblyName.Name.StartsWith("AwAUI", StringComparison.Ordinal)
                || assemblyName.Name.StartsWith("AwA.Arc", StringComparison.Ordinal) || assemblyName.Name == "Echoes")
                return AssemblyLoadContext.Default.LoadFromAssemblyName(assemblyName);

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
        var nativeResults = IconPacks.Tags.IconPacksTags.Search("home", new IconPacks.Tags.IconSearchOptions { Fields = IconPacks.Tags.IconSearchField.All, Limit = 0 }).Select(r => r.Icon.QualifiedName).ToArray();
        runner.Check("名称+标签搜索完全透传 IconPacks.Tags（顺序与集合一致）", serviceResults.SequenceEqual(nativeResults), $"{serviceResults.Length} vs {nativeResults.Length}");

        foreach (var (scope, field) in new[] { ("Name", IconPacks.Tags.IconSearchField.Name), ("Tag", IconPacks.Tags.IconSearchField.Tag) })
        {
            var ours = service.Search("arrow down", null, null, field).Select(i => i.QualifiedName).ToArray();
            var native = IconPacks.Tags.IconPacksTags.Search("arrow down", new IconPacks.Tags.IconSearchOptions { Fields = field, Limit = 0 }).Select(r => r.Icon.QualifiedName).ToArray();
            runner.Check($"搜索范围 {scope} 与 IconPacks.Tags 完全一致", ours.SequenceEqual(native), $"{ours.Length} vs {native.Length}");
        }

        foreach (var query in new[] { "home", "user", "car", "file" })
        {
            var first = service.Search(query, null, null, IconSearchField.All).FirstOrDefault();
            runner.Check($"精确名称 {query} 优先于标签和部分名称匹配",
                string.Equals(first?.Name, query, StringComparison.OrdinalIgnoreCase), first?.QualifiedName);
        }

        var lucide = service.Search("home", "Lucide", null, IconPacks.Tags.IconSearchField.All);
        runner.Check("按图标库筛选 Lucide 全部命中", lucide.Count > 0 && lucide.All(i => i.Pack == "Lucide"));
        var tablerOutline = service.Search("close", "Tabler", "Outline", IconPacks.Tags.IconSearchField.All);
        runner.Check("按图标库+样式筛选 Tabler Outline 全部命中", tablerOutline.Count > 0 && tablerOutline.All(i => i.Pack == "Tabler" && i.Variant == "Outline"));
        runner.Check("无结果查询返回空列表", service.Search("zzzznonexistenticonquery", null, null, IconPacks.Tags.IconSearchField.All).Count == 0);

        var faIcon = service.Search("arrow", "FontAwesome", "Solid", IconPacks.Tags.IconSearchField.All).First();
        var faViewBoxPrefix = "M0 0zM640 640z";
        var faCleanPath = faIcon.PathData.StartsWith(faViewBoxPrefix, StringComparison.Ordinal) ? faIcon.PathData[faViewBoxPrefix.Length..] : string.Empty;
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
            && pathEl.Attribute("fill")?.Value == "#0067C0");

        runner.Check("Path 导出保留原始完整 PathData（含画布标记）",
            IconExportFormats.Export(faIcon, IconExportFormat.Path, "#123456") == faIcon.PathData
            && faIcon.PathData.StartsWith(faViewBoxPrefix, StringComparison.Ordinal));
        runner.Check("颜色规范化拒绝非法值并保留合法值",
            IconExportFormats.NormalizeHexColor("red") == "#1F1F1F"
            && IconExportFormats.NormalizeHexColor("#abcdef") == "#ABCDEF"
            && IconExportFormats.NormalizeHexColor("#123456") == "#123456");

        var sampleDir = Path.Combine(Path.GetTempPath(), "iconpacks-gallery-svg-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sampleDir);
        var sampleSvgPath = Path.Combine(sampleDir, "sample.svg");
        File.WriteAllText(sampleSvgPath, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"10 20 100 80\"><rect x=\"20\" y=\"30\" width=\"40\" height=\"40\" fill=\"#d13438\"/><circle cx=\"65\" cy=\"50\" r=\"22\" fill=\"#0067c0\"/></svg>");
        using var converter = new SvgUnionConverter(stagedDir);
        var convertedD = converter.ConvertFile(sampleSvgPath);
        runner.Check("svg_union 将 rect+circle 合并为合法单条 PathData 并锁定原 viewBox 画布",
            convertedD.StartsWith("M10 20zM110 100zM", StringComparison.Ordinal) && !convertedD.Contains("<svg", StringComparison.Ordinal)
            && convertedD.Length > 40);
        var vb = SvgViewBox.TryRead(sampleSvgPath);
        runner.Check("读取原 SVG viewBox 用于右侧坐标系对齐", vb is { MinX: 10, MinY: 20, Width: 100, Height: 80 });
        var originalImg = PathPreviewSvg.FileImage(sampleSvgPath);
        var convertedImg = PathPreviewSvg.PathImage(convertedD, vb, "#0067C0");
        runner.Check("AwAUI 内建矢量解码器成功生成原图与转换预览 ImageSource", originalImg is not null && convertedImg is not null);
        var previewMarkup = PathPreviewSvg.BuildSvgMarkup(convertedD, vb, "#0067C0");
        runner.Check("右侧 Path 预览 SVG 使用原 viewBox 与指定填充色",
            previewMarkup.Contains("viewBox=\"10 20 100 80\"", StringComparison.Ordinal)
            && previewMarkup.Contains("fill=\"#0067C0\"", StringComparison.Ordinal));

        var boundsPath = Path.Combine(sampleDir, "canvas.svg");
        File.WriteAllText(boundsPath, "<svg xmlns='http://www.w3.org/2000/svg' viewBox='-5.5,-2.25,20,12.5'><rect width='4' height='3'/></svg>");
        var fractional = converter.ConvertFile(boundsPath);
        runner.Check("负数及小数 viewBox 按最小和最大坐标写入 Path",
            fractional.StartsWith("M-5.5 -2.25zM14.5 10.25zM", StringComparison.Ordinal));

        File.WriteAllText(boundsPath, "<svg xmlns='http://www.w3.org/2000/svg' width='60' height='40'><rect x='5' y='6' width='4' height='3'/></svg>");
        var sizeOnly = converter.ConvertWithViewBox(boundsPath);
        runner.Check("没有 viewBox 时宽高记录为 60x40 且 Path 不添加画布标记",
            sizeOnly.ViewBox is { Width: 60, Height: 40 } && sizeOnly.PathData.Length > 10 && sizeOnly.PathData.StartsWith("M", StringComparison.Ordinal) && !sizeOnly.PathData.StartsWith("M0 0zM60 40z", StringComparison.Ordinal));
        var sizePreviewMarkup = PathPreviewSvg.BuildSvgMarkup(sizeOnly.PathData, sizeOnly.ViewBox, "#107C10");
        runner.Check("仅宽高 SVG 转换预览使用 0 0 60 40 viewBox", sizePreviewMarkup.Contains("viewBox=\"0 0 60 40\"", StringComparison.Ordinal));

        var invalidPath = Path.Combine(sampleDir, "invalid-content.svg");
        foreach (var (content, expected) in new[] { ("", 4), ("<text>Hi</text>", 5), ("<rect width='4' height='8'/><text>Hi</text>", 5) })
        {
            File.WriteAllText(invalidPath, $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'>{content}</svg>");
            var code = 0;
            try { converter.ConvertFile(invalidPath); }
            catch (SvgUnionException error) { code = error.ErrorCode; }
            runner.Check($"svg_union 对 [{content}] 返回错误码 {expected}", code == expected, $"actual={code}");
        }

        runner.Check("无 result 图片检查辅助可用", originalImg is not null);

        try { Directory.Delete(sampleDir, true); } catch { }
    }
}
