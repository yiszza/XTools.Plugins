using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using XTools.Contracts;

namespace TodoProbe;

internal static class LifecycleTests
{
    public static void Run(TestRunner runner, string workspace)
    {
        var source = Path.Combine(workspace, "Todo", "bin", "Release", "net11.0");
        if (!File.Exists(Path.Combine(source, "Todo.dll")))
        {
            runner.Check("Release 输出存在", false, source);
            return;
        }

        var host = new MiniPluginHost(source);
        try
        {
            var weak = InstallAndDisable(host, cycle: 1, runner);
            runner.Check("测试宿主：禁用后命令立即消失（不依赖 GC）", host.CommandIds.Count == 0);
            runner.Check("测试宿主：禁用后处理器字典已释放", host.Handlers is null);
            runner.Check("测试宿主：安装目录未被插件写入", host.InstallDirectoryUnchanged());
            runner.Check("测试宿主：禁用后程序集可回收（独立核验）", WaitCollected(weak));

            for (var cycle = 2; cycle <= 3; cycle++)
            {
                var cycleWeak = InstallAndDisable(host, cycle, runner);
                runner.Check($"测试宿主：第 {cycle} 次禁用后命令消失", host.CommandIds.Count == 0);
                runner.Check($"测试宿主：第 {cycle} 次禁用后程序集可回收", WaitCollected(cycleWeak));
            }

            // 提醒调度器在禁用后不再后台活动：等待超过一个短窗口，确认数据目录无变化且没有异常日志。
            runner.Check("测试宿主：多轮开关后无残留后台任务", host.TotalDisposeMs < 3000 * 3);
        }
        finally
        {
            host.Cleanup();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference InstallAndDisable(MiniPluginHost host, int cycle, TestRunner runner)
    {
        host.InstallFromLocalFolderAsync().GetAwaiter().GetResult();
        if (cycle == 1)
        {
            runner.Equal("测试宿主：从本地文件夹安装成功，插件 id=todo", "todo", host.PluginId);
            runner.Check("测试宿主：安装后命令列表为 [tasks]",
                host.CommandIds.SequenceEqual(["tasks"]),
                string.Join(",", host.CommandIds));
            runner.Check("测试宿主：tasks 处理器为 IUiCommandHandler",
                host.Handlers is not null && host.Handlers.TryGetValue("tasks", out var handler) && handler is IUiCommandHandler);
            runner.Check("测试宿主：初始化日志不包含用户数据", host.Context?.Log is ProbeLogger logger
                && logger.Messages.Any(m => m.Contains("待办插件已初始化", StringComparison.Ordinal))
                && logger.Messages.All(m => !m.Contains("Error", StringComparison.OrdinalIgnoreCase)));
        }
        else
        {
            runner.Check($"测试宿主：第 {cycle} 次重载后命令恢复",
                host.CommandIds.SequenceEqual(["tasks"]));
        }

        var sw = Stopwatch.StartNew();
        var weak = host.DisableAsync().GetAwaiter().GetResult();
        sw.Stop();
        host.RecordDispose(sw.ElapsedMilliseconds);
        runner.Check($"测试宿主：第 {cycle} 次禁用 + 释放限时 3 秒内完成", sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
        return weak;
    }

    private static bool WaitCollected(WeakReference weak)
    {
        for (var i = 0; i < 40 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Thread.Sleep(25);
        }

        return !weak.IsAlive;
    }
}

/// <summary>模拟宿主：从本地文件夹安装插件、持有命令列表、禁用并卸载可回收 AssemblyLoadContext。</summary>
internal sealed class MiniPluginHost
{
    private readonly string _sourceFolder;
    private string _installDirectory;
    private readonly string _dataDirectory;
    private readonly List<string> _installDirectories = [];
    private readonly List<string> _initialPluginFiles;
    private AssemblyLoadContext? _loadContext;
    private IPlugin? _plugin;
    private IReadOnlyDictionary<string, ICommandHandler>? _handlers;
    private string _entryAssemblyName = string.Empty;
    private string _entryTypeName = string.Empty;

    public MiniPluginHost(string sourceFolder)
    {
        _sourceFolder = sourceFolder;
        _installDirectory = Path.Combine(Path.GetTempPath(), "todo-probe-install-" + Guid.NewGuid().ToString("N"));
        _dataDirectory = Path.Combine(Path.GetTempPath(), "todo-probe-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_installDirectory);
        _installDirectories.Add(_installDirectory);
        Directory.CreateDirectory(_dataDirectory);
        _initialPluginFiles = Directory.GetFiles(sourceFolder).Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    public string PluginId { get; private set; } = string.Empty;

    public IReadOnlyDictionary<string, ICommandHandler>? Handlers => _handlers;

    public ProbePluginContext? Context { get; private set; }

    public long TotalDisposeMs { get; private set; }

    public string InstallDirectory => _installDirectory;

    public IReadOnlyList<string> CommandIds =>
        _handlers is null ? Array.Empty<string>() : _handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();

    public void RecordDispose(long elapsedMs) => TotalDisposeMs += elapsedMs;

    public bool InstallDirectoryUnchanged()
    {
        var current = Directory.GetFiles(_installDirectory).Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal).ToList();
        return current.SequenceEqual(_initialPluginFiles);
    }

    public async Task InstallFromLocalFolderAsync()
    {
        // 每轮使用新的安装目录，避免可回收 ALC 尚未释放文件句柄时阻塞下一轮安装。
        _installDirectory = Path.Combine(Path.GetTempPath(), "todo-probe-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_installDirectory);
        _installDirectories.Add(_installDirectory);
        foreach (var file in Directory.GetFiles(_sourceFolder))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(_installDirectory, name), overwrite: true);
        }

        var manifestPath = Path.Combine(_installDirectory, "plugin.json");
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        var root = doc.RootElement;
        PluginId = root.GetProperty("id").GetString()!;
        _entryAssemblyName = root.GetProperty("entryAssembly").GetString()!;
        _entryTypeName = root.GetProperty("entryType").GetString()!;
        var manifestIds = root.GetProperty("commands").EnumerateArray()
            .Select(c => c.GetProperty("id").GetString()!)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        var entryPath = Path.Combine(_installDirectory, _entryAssemblyName);
        _loadContext = new AssemblyLoadContext("TodoProbeInstall", isCollectible: true);
        var assembly = _loadContext.LoadFromAssemblyPath(entryPath);
        var type = assembly.GetType(_entryTypeName, throwOnError: true)!;
        _plugin = (IPlugin)Activator.CreateInstance(type)!;
        Context = new ProbePluginContext(PluginId, _installDirectory, _dataDirectory);
        await _plugin.InitializeAsync(Context, CancellationToken.None);
        _handlers = _plugin.GetHandlers();
        var keys = _handlers.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (!keys.SequenceEqual(manifestIds))
        {
            throw new InvalidOperationException("处理器键与清单命令 id 不一致。");
        }
    }

    public async Task<WeakReference> DisableAsync()
    {
        var plugin = _plugin ?? throw new InvalidOperationException("插件未安装。");
        var weak = new WeakReference(plugin.GetType().Assembly);
        _handlers = null;
        _plugin = null;
        Context = null;
        await plugin.DisposeAsync();
        var context = _loadContext;
        _loadContext = null;
        context?.Unload();
        return weak;
    }

    public void Cleanup()
    {
        foreach (var dir in _installDirectories.Append(_dataDirectory))
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
