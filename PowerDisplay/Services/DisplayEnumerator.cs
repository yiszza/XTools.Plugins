using static PowerDisplay.Services.NativeDisplay;
using PowerDisplay.Localization;

namespace PowerDisplay.Services;

/// <summary>
/// 一个已配对的物理显示器目标：稳定的设备 ID、显示配置信息、HMONITOR 与物理显示器句柄。
/// A paired physical display target: stable device id, display config info, HMONITOR, and physical monitor handle.
/// </summary>
internal sealed class DisplayTarget
{
    public required string Id { get; init; }

    public required string DevicePath { get; init; }

    public required string Name { get; init; }

    public required string GdiDeviceName { get; init; }

    public required int Number { get; init; }

    public required IntPtr HMonitor { get; init; }

    /// <summary>物理显示器句柄；交给 <see cref="DisplayMonitor"/> 后由后者释放。</summary>
    public IntPtr PhysicalHandle { get; init; }
}

/// <summary>
/// 枚举活动显示器：QueryDisplayConfig 给出设备路径 / 友好名 / GDI 名，EnumDisplayMonitors 给出 HMONITOR，
/// Dxva2 给出物理显示器句柄。只保留能通过 DDC/CI 与物理显示器配对的目标。
/// Enumerates active displays: QueryDisplayConfig supplies device path, friendly name and GDI name;
/// EnumDisplayMonitors supplies HMONITOR; Dxva2 supplies the physical monitor handles.
/// </summary>
internal static unsafe class DisplayEnumerator
{
    private const int MaxQueryAttempts = 3;

    internal static List<DisplayTarget> EnumerateTargets()
    {
        var results = new List<DisplayTarget>();
        var paths = QueryActivePaths();
        if (paths.Count == 0)
        {
            return results;
        }

        var monitors = EnumerateMonitors();
        if (monitors.Count == 0)
        {
            return results;
        }

        // 按 GDI 名分组：复制模式下多个目标共用一个显示源（同一个 HMONITOR）。
        // Group by GDI name: in duplicate mode several targets share one display source (one HMONITOR).
        var groups = new List<(string GdiName, List<(string DevicePath, string FriendlyName)> Paths)>();
        foreach (var path in paths)
        {
            var group = groups.FindIndex(g => string.Equals(g.GdiName, path.GdiName, StringComparison.OrdinalIgnoreCase));
            if (group < 0)
            {
                groups.Add((path.GdiName, [(path.DevicePath, path.FriendlyName)]));
            }
            else
            {
                groups[group].Paths.Add((path.DevicePath, path.FriendlyName));
            }
        }

        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (gdiName, groupPaths) in groups)
        {
            var match = monitors.FindIndex(m => string.Equals(m.GdiName, gdiName, StringComparison.OrdinalIgnoreCase));
            if (match < 0)
            {
                continue;
            }

            var hMonitor = monitors[match].HMonitor;
            var physicals = GetPhysicalMonitors(hMonitor);
            if (physicals.Count == 0)
            {
                continue;
            }

            // 与 PowerToys 一致：过滤掉空句柄后按顺序与同组的显示路径配对。
            // Same as PowerToys: after filtering null handles, pair by index with the paths that share this GDI source.
            for (var i = 0; i < physicals.Count; i++)
            {
                var physicalHandle = physicals[i];
                if (i >= groupPaths.Count)
                {
                    DestroyPhysicalMonitor(physicalHandle);
                    continue;
                }

                var (devicePath, friendlyName) = groupPaths[i];
                var id = MonitorIdentity.FromDevicePath(devicePath);
                if (string.IsNullOrEmpty(id) || !usedIds.Add(id))
                {
                    DestroyPhysicalMonitor(physicalHandle);
                    continue;
                }

                results.Add(new DisplayTarget
                {
                    Id = id,
                    DevicePath = devicePath,
                    Name = ResolveName(friendlyName, results.Count + 1),
                    GdiDeviceName = gdiName,
                    Number = results.Count + 1,
                    HMonitor = hMonitor,
                    PhysicalHandle = physicalHandle,
                });
            }
        }

        return results;
    }

    private static string ResolveName(string friendlyName, int number)
    {
        var name = friendlyName.Trim();
        if (name.Length == 0 || name.Contains("Generic", StringComparison.OrdinalIgnoreCase))
        {
            name = string.Empty;
        }

        return name.Length > 0 ? name : string.Format(Strings.display_fallback_name.CurrentValue, number);
    }

    private static List<(string GdiName, string DevicePath, string FriendlyName)> QueryActivePaths()
    {
        var results = new List<(string GdiName, string DevicePath, string FriendlyName)>();
        for (var attempt = 0; attempt < MaxQueryAttempts; attempt++)
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var pathCount, out var modeCount) != 0 || pathCount == 0)
            {
                return results;
            }

            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[Math.Max(modeCount, 1)];
            int status;
            uint actualPaths;
            fixed (PathInfo* pathsPtr = paths)
            fixed (ModeInfo* modesPtr = modes)
            {
                actualPaths = pathCount;
                var actualModes = modeCount;
                status = QueryDisplayConfig(QdcOnlyActivePaths, ref actualPaths, pathsPtr, ref actualModes, modesPtr, IntPtr.Zero);
            }

            if (status == ErrorInsufficientBuffer)
            {
                continue;
            }

            if (status != 0)
            {
                return results;
            }

            for (var i = 0; i < actualPaths && i < paths.Length; i++)
            {
                var path = paths[i];
                var sourceName = new SourceDeviceName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = DeviceInfoGetSourceName,
                        Size = (uint)sizeof(SourceDeviceName),
                        AdapterId = path.SourceInfo.AdapterId,
                        Id = path.SourceInfo.Id,
                    },
                };
                if (GetSourceDeviceName(&sourceName) != 0)
                {
                    continue;
                }

                var targetName = new TargetDeviceName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = DeviceInfoGetTargetName,
                        Size = (uint)sizeof(TargetDeviceName),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id,
                    },
                };
                if (GetTargetDeviceName(&targetName) != 0)
                {
                    continue;
                }

                var gdiName = ReadFixedString(sourceName.ViewGdiDeviceName, 32);
                var devicePath = ReadFixedString(targetName.MonitorDevicePath, 128);
                var friendlyName = ReadFixedString(targetName.MonitorFriendlyDeviceName, 64);

                if (gdiName.Length == 0 || devicePath.Length == 0)
                {
                    continue;
                }

                results.Add((gdiName, devicePath, friendlyName));
            }

            return results;
        }

        return results;
    }

    private static List<(IntPtr HMonitor, string GdiName)> EnumerateMonitors()
    {
        var monitors = new List<(IntPtr HMonitor, string GdiName)>();
        MonitorEnumProc callback = (hMonitor, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = (uint)sizeof(MonitorInfoEx) };
            if (GetMonitorInfo(hMonitor, &info))
            {
                var name = ReadFixedString(info.DeviceName, 32);

                if (name.Length > 0)
                {
                    monitors.Add((hMonitor, name));
                }
            }

            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return monitors;
    }

    private static List<IntPtr> GetPhysicalMonitors(IntPtr hMonitor)
    {
        var handles = new List<IntPtr>();
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) || count == 0 || count > 32)
        {
            return handles;
        }

        var physicals = new PhysicalMonitor[count];
        fixed (PhysicalMonitor* ptr = physicals)
        {
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, ptr))
            {
                return handles;
            }
        }

        for (var i = 0; i < count; i++)
        {
            // 不按 0 值过滤：个别系统上 Dxva2 会返回 0 作为有效物理句柄，是否可用由后续 DDC 读取判定。
            // Do not filter out zero handles: on some systems Dxva2 returns 0 as a valid physical handle;
            // usability is decided by the DDC reads that follow.
            handles.Add(physicals[i].Handle);
        }

        return handles;
    }
}

/// <summary>把 QueryDisplayConfig 返回的设备路径转换为稳定的显示器 ID（去掉末尾的 #{GUID}）。</summary>
internal static class MonitorIdentity
{
    public static string FromDevicePath(string? devicePath)
    {
        if (string.IsNullOrEmpty(devicePath))
        {
            return string.Empty;
        }

        var guidStart = devicePath.IndexOf("#{", StringComparison.Ordinal);
        return guidStart < 0 ? devicePath : devicePath[..guidStart];
    }
}
