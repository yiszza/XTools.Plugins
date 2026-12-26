using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using XTools.Contracts;
using PowerDisplay.Services;

// 命令行诊断工具：枚举亮度可控显示器、打印当前亮度与所用接口，或驱动控制器做端到端自检。
// Command-line diagnostic: enumerate brightness-capable displays with their brightness and backend,
// or drive the controller for an end-to-end self-check.
Console.OutputEncoding = Encoding.UTF8;

if (args.Length >= 1 && args[0] == "--diag")
{
    ProbeDiagnostics.Run();
    return 0;
}

if (args.Length >= 1 && args[0] == "--controller-test")
{
    var probeContext = new FakePluginContext();
    await using var controller = new DisplayController(probeContext);
    await controller.RefreshAsync(CancellationToken.None);
    Console.WriteLine($"monitors: {controller.Monitors.Count}");
    foreach (var monitor in controller.Monitors)
    {
        Console.WriteLine($"  {monitor.Name}: {monitor.Percent}% via {monitor.Backend}  [{monitor.Id}]");
    }

    var target = controller.Monitors.FirstOrDefault();
    if (target is not null)
    {
        var start = target.Percent;
        var up = await controller.AdjustBrightnessAsync(2, CancellationToken.None);
        Console.WriteLine($"adjust +2 => {up}  now={target.Percent}%");
        var down = await controller.AdjustBrightnessAsync(-2, CancellationToken.None);
        Console.WriteLine($"adjust -2 => {down}  now={target.Percent}%");
        await Task.Delay(300);
        Console.WriteLine("storage: " + string.Join(", ", probeContext.Storage.GetAll().Select(pair => $"{pair.Key}={pair.Value}")));
        Console.WriteLine($"restored={target.Percent == start} (started at {start}%)");
    }

    await controller.DisposeAsync();
    return 0;
}

var log = new ConsoleLog();
var targets = DisplayEnumerator.EnumerateTargets();
Console.WriteLine($"Enumerated {targets.Count} physical display target(s).");

foreach (var target in targets)
{
    Console.WriteLine($"- {target.Name}  [{target.Id}]  GDI={target.GdiDeviceName}  #{target.Number}");
    using var monitor = DisplayMonitor.TryCreate(target, log, (_, _) => { }, (_, _) => { }, CancellationToken.None);
    if (monitor is null)
    {
        Console.WriteLine("  (no usable DDC/CI brightness control)");
        continue;
    }

    Console.WriteLine($"  brightness={monitor.Percent}%  backend={monitor.Backend}");

    if (args.Length >= 3 && args[0] == "--set" && monitor.Name.Contains(args[1], StringComparison.OrdinalIgnoreCase))
    {
        if (int.TryParse(args[2], out var percent))
        {
            var result = await monitor.SetAsync(percent, CancellationToken.None);
            Console.WriteLine($"  set {percent}%: {(result.Success ? "OK" : result.Error)}  now={monitor.Percent}%");
        }
    }
}

return 0;

internal static unsafe class ProbeDiagnostics
{
    internal static void Run()
    {
        var bufferResult = NativeDisplay.GetDisplayConfigBufferSizes(NativeDisplay.QdcOnlyActivePaths, out var pathCount, out var modeCount);
        Console.WriteLine($"GetDisplayConfigBufferSizes -> {bufferResult}, paths={pathCount}, modes={modeCount}");
        if (bufferResult == 0 && pathCount > 0)
        {
            var paths = new NativeDisplay.PathInfo[pathCount];
            var modes = new NativeDisplay.ModeInfo[Math.Max(modeCount, 1)];
            fixed (NativeDisplay.PathInfo* pathPointer = paths)
            fixed (NativeDisplay.ModeInfo* modePointer = modes)
            {
                uint actualPaths = pathCount;
                var actualModes = modeCount;
                var queryResult = NativeDisplay.QueryDisplayConfig(
                    NativeDisplay.QdcOnlyActivePaths,
                    ref actualPaths,
                    pathPointer,
                    ref actualModes,
                    modePointer,
                    IntPtr.Zero);
                Console.WriteLine($"QueryDisplayConfig -> {queryResult}, actualPaths={actualPaths}, actualModes={actualModes}");

                for (var i = 0; i < actualPaths && i < paths.Length; i++)
                {
                    var path = paths[i];
                    var sourceName = new NativeDisplay.SourceDeviceName
                    {
                        Header = new NativeDisplay.DeviceInfoHeader
                        {
                            Type = NativeDisplay.DeviceInfoGetSourceName,
                            Size = (uint)sizeof(NativeDisplay.SourceDeviceName),
                            AdapterId = path.SourceInfo.AdapterId,
                            Id = path.SourceInfo.Id,
                        },
                    };
                    var sourceResult = NativeDisplay.GetSourceDeviceName(&sourceName);
                    var gdi = sourceResult == 0 ? NativeDisplay.ReadFixedString(sourceName.ViewGdiDeviceName, 32) : $"<err {sourceResult}>";

                    var targetName = new NativeDisplay.TargetDeviceName
                    {
                        Header = new NativeDisplay.DeviceInfoHeader
                        {
                            Type = NativeDisplay.DeviceInfoGetTargetName,
                            Size = (uint)sizeof(NativeDisplay.TargetDeviceName),
                            AdapterId = path.TargetInfo.AdapterId,
                            Id = path.TargetInfo.Id,
                        },
                    };
                    var targetResult = NativeDisplay.GetTargetDeviceName(&targetName);
                    var friendly = targetResult == 0 ? NativeDisplay.ReadFixedString(targetName.MonitorFriendlyDeviceName, 64) : $"<err {targetResult}>";
                    var devicePath = targetResult == 0 ? NativeDisplay.ReadFixedString(targetName.MonitorDevicePath, 128) : string.Empty;
                    Console.WriteLine($"  path[{i}]: source={gdi} target={friendly} devicePath={devicePath}");
                }
            }
        }

        NativeDisplay.MonitorEnumProc callback = (hMonitor, _, _, _) =>
        {
            OnMonitor(hMonitor);
            return true;
        };
        NativeDisplay.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
    }

    private static void OnMonitor(IntPtr hMonitor)
    {
        var info = new NativeDisplay.MonitorInfoEx { Size = (uint)sizeof(NativeDisplay.MonitorInfoEx) };
        var infoOk = NativeDisplay.GetMonitorInfo(hMonitor, &info);
        var gdiName = infoOk ? NativeDisplay.ReadFixedString(info.DeviceName, 32) : "<fail>";
        var countOk = NativeDisplay.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var physicalCount);
        Console.WriteLine($"hmonitor=0x{hMonitor:X} gdi={gdiName} GetNumberOfPhysicalMonitors={countOk} count={physicalCount}");
        if (!countOk || physicalCount is <= 0 or > 32)
        {
            return;
        }

        var physicals = new NativeDisplay.PhysicalMonitor[physicalCount];
        fixed (NativeDisplay.PhysicalMonitor* physicalPointer = physicals)
        {
            var listOk = NativeDisplay.GetPhysicalMonitorsFromHMONITOR(hMonitor, physicalCount, physicalPointer);
            Console.WriteLine($"    GetPhysicalMonitors -> {listOk}, err={Marshal.GetLastWin32Error()}");
            if (!listOk)
            {
                return;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var k = 0; k < physicalCount; k++)
            {
                var physical = physicals[k];
                var description = NativeDisplay.ReadFixedString(physical.Description, 128);
                Console.WriteLine($"    physical[{k}] handle=0x{(long)physical.Handle:X} desc={description}");

                watch.Restart();
                var highOk = NativeDisplay.GetMonitorBrightness(physical.Handle, out var minimum, out var current, out var maximum);
                Console.WriteLine($"      GetMonitorBrightness -> {highOk} min={minimum} current={current} max={maximum} err={Marshal.GetLastWin32Error()} ({watch.ElapsedMilliseconds} ms)");

                watch.Restart();
                var vcpOk = NativeDisplay.GetVCPFeatureAndVCPFeatureReply(physical.Handle, NativeDisplay.VcpBrightness, IntPtr.Zero, out var vcpCurrent, out var vcpMaximum);
                Console.WriteLine($"      GetVCP 0x10 -> {vcpOk} current={vcpCurrent} max={vcpMaximum} err={Marshal.GetLastWin32Error()} ({watch.ElapsedMilliseconds} ms)");

                if (highOk || vcpOk)
                {
                    NativeDisplay.DestroyPhysicalMonitor(physical.Handle);
                }
            }
        }
    }
}

internal sealed class ConsoleLog : IPluginLogger
{
    public void Debug(string message) => Console.WriteLine($"  [DBG] {message}");

    public void Info(string message) => Console.WriteLine($"  [INF] {message}");

    public void Warn(string message) => Console.WriteLine($"  [WRN] {message}");

    public void Error(string message, Exception? exception = null) => Console.WriteLine($"  [ERR] {message} {exception}");
}

internal sealed class MemoryStorage : IPluginStorage
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

    public void Set(string key, string? value)
    {
        if (value is null)
        {
            _values.TryRemove(key, out _);
        }
        else
        {
            _values[key] = value;
        }
    }

    public bool Remove(string key) => _values.TryRemove(key, out _);

    public IReadOnlyDictionary<string, string> GetAll() => new Dictionary<string, string>(_values, StringComparer.Ordinal);
}

internal sealed class FakePluginContext : IPluginContext
{
    public string PluginId => "power-display-probe";

    public string PluginDirectory => AppContext.BaseDirectory;

    public string DataDirectory => Path.Combine(AppContext.BaseDirectory, "probe-data");

    public IPluginStorage Storage { get; } = new MemoryStorage();

    public IPluginLogger Log { get; } = new ConsoleLog();

    public Version HostVersion => new(1, 0, 0);
}
