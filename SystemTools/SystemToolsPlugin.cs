using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using XTools.Contracts;
using SystemTools.Localization;

namespace SystemTools;

/// <summary>
/// 系统工具插件：一个插件提供一组常用的 Windows 系统命令，各自带独立图标。
/// The system tools plugin: a single plugin provides a set of common Windows system commands, each with its own icon.
/// </summary>
public sealed class SystemToolsPlugin : IPlugin
{
    private IPluginContext? _context;

    /// <inheritdoc />
    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _context = context;
        context.Log.Info("系统工具已初始化。");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        var context = _context ?? throw new InvalidOperationException(Strings.systemtools_system_tools_plugin_043.CurrentValue);
        var confirmation = new AwAuiConfirmationService(context);
        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            // 电源与会话。Power and session.
            ["lock"] = new LockHandler(context),
            ["sleep"] = RequireConfirmation(context, "sleep", new SleepHandler(context), confirmation),
            ["shutdown"] = RequireConfirmation(context, "shutdown", new ShutdownHandler(context), confirmation),
            ["restart"] = RequireConfirmation(context, "restart", new RestartHandler(context), confirmation),
            ["power-options"] = ShellActionHandler.Simple(context, "powercfg.cpl", () => Strings.systemtools_shell_power_options.CurrentValue),

            // 回收站。Recycle bin.
            ["empty-recycle"] = RequireConfirmation(context, "empty-recycle", new EmptyRecycleBinHandler(context), confirmation),
            ["open-recycle"] = new OpenRecycleBinHandler(context),

            // Windows 设置与控制面板。Windows Settings and Control Panel.
            ["open-settings"] = new OpenWindowsSettingsHandler(context),
            ["control-panel"] = new OpenControlPanelHandler(context),
            ["sys-pages"] = new SysPagesHandler(context),
            ["appwiz"] = ShellActionHandler.Simple(context, "appwiz.cpl", () => Strings.systemtools_shell_appwiz.CurrentValue),
            ["date-time"] = ShellActionHandler.Simple(context, "timedate.cpl", () => Strings.systemtools_shell_date_time.CurrentValue),

            // 管理工具。Administrative tools.
            ["task-manager"] = new OpenTaskManagerHandler(context),
            ["services"] = new OpenServicesHandler(context),
            ["device-manager"] = new OpenDeviceManagerHandler(context),
            ["env-vars"] = new OpenEnvVarsHandler(context),
            ["registry"] = ShellActionHandler.Simple(context, "regedit.exe", () => Strings.systemtools_shell_registry.CurrentValue),
            ["event-viewer"] = ShellActionHandler.Simple(context, "eventvwr.msc", () => Strings.systemtools_shell_event_viewer.CurrentValue),
            ["resource-monitor"] = ShellActionHandler.Simple(context, "resmon.exe", () => Strings.systemtools_shell_resource_monitor.CurrentValue),
            ["perf-monitor"] = ShellActionHandler.Simple(context, "perfmon.exe", () => Strings.systemtools_shell_perf_monitor.CurrentValue),
            ["task-scheduler"] = ShellActionHandler.Simple(context, "taskschd.msc", () => Strings.systemtools_shell_task_scheduler.CurrentValue),
            ["msconfig"] = ShellActionHandler.Simple(context, "msconfig.exe", () => Strings.systemtools_shell_msconfig.CurrentValue),
            ["startup-folder"] = ShellActionHandler.Simple(context, "explorer.exe", "shell:startup", () => Strings.systemtools_shell_startup_folder.CurrentValue),

            // 磁盘与文件。Disk and files.
            ["disk-management"] = ShellActionHandler.Simple(context, "diskmgmt.msc", () => Strings.systemtools_shell_disk_management.CurrentValue),
            ["disk-cleanup"] = ShellActionHandler.Simple(context, "cleanmgr.exe", () => Strings.systemtools_shell_disk_cleanup.CurrentValue),
            ["open-temp"] = new OpenTempHandler(context),
            ["open-hosts"] = new OpenHostsHandler(context),

            // 网络与系统信息。Network and system information.
            ["network-connections"] = ShellActionHandler.Simple(context, "ncpa.cpl", () => Strings.systemtools_shell_network_connections.CurrentValue),
            ["flush-dns"] = new FlushDnsHandler(context),
            ["ip"] = new IpInfoHandler(context),
            ["mac"] = new MacInfoHandler(context),
            ["disks"] = new DiskSpaceHandler(context),
            ["sys-summary"] = new SystemSummaryHandler(context),
            ["sysinfo"] = ShellActionHandler.Simple(context, "msinfo32.exe", () => Strings.systemtools_shell_sysinfo.CurrentValue),
            ["dxdiag"] = ShellActionHandler.Simple(context, "dxdiag.exe", () => Strings.systemtools_shell_dxdiag.CurrentValue),

            // 终端与常用工具。Terminals and everyday tools.
            ["cmd"] = ShellActionHandler.Terminal(context, "cmd.exe", () => Strings.systemtools_shell_cmd.CurrentValue),
            ["powershell"] = ShellActionHandler.Terminal(context, "powershell.exe", () => "PowerShell"),
            ["terminal"] = ShellActionHandler.Terminal(context, "wt.exe", () => Strings.systemtools_shell_terminal.CurrentValue),
            ["notepad"] = ShellActionHandler.Simple(context, "notepad.exe", () => Strings.systemtools_shell_notepad.CurrentValue),
            ["calc"] = ShellActionHandler.Simple(context, "calc.exe", () => Strings.systemtools_shell_calc.CurrentValue),
            ["snip"] = ShellActionHandler.Simple(context, "ms-screenclip:", () => Strings.systemtools_shell_snip.CurrentValue),
            ["volume-mixer"] = ShellActionHandler.Simple(context, "sndvol.exe", () => Strings.systemtools_shell_volume_mixer.CurrentValue),

            // 桌面维护。Desktop maintenance.
            ["restart-explorer"] = RequireConfirmation(context, "restart-explorer", new RestartExplorerHandler(context), confirmation),
        };
    }

    private static IActionCommandHandler RequireConfirmation(
        IPluginContext context,
        string commandId,
        IActionCommandHandler inner,
        IConfirmationService confirmation) =>
        new ConfirmationRequiredHandler(
            context,
            commandId,
            inner,
            () => DangerousActionPrompts.Create(commandId),
            confirmation);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// 锁定电脑。
/// Locks the computer.
/// </summary>
internal sealed class LockHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public LockHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (LockWorkStation())
        {
            _context.Log.Info("已锁定电脑。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        var error = Marshal.GetLastWin32Error();
        _context.Log.Warn($"锁定电脑失败，错误码 {error}。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(
            string.Format(Strings.systemtools_system_tools_plugin_042.CurrentValue, error)));
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}

/// <summary>
/// 让电脑进入睡眠。
/// Puts the computer to sleep.
/// </summary>
internal sealed class SleepHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public SleepHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (SetSuspendState(false, false, false))
        {
            _context.Log.Info("电脑已进入睡眠。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        var error = Marshal.GetLastWin32Error();
        _context.Log.Warn($"睡眠失败，错误码 {error}。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(
            string.Format(Strings.systemtools_system_tools_plugin_041.CurrentValue, error)));
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}

/// <summary>
/// 立即关机。
/// Shuts the computer down immediately.
/// </summary>
internal sealed class ShutdownHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public ShutdownHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("shutdown", "/s /t 0"))
        {
            _context.Log.Info("已发起关机。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("关机失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_040.CurrentValue));
    }
}

/// <summary>
/// 立即重启。
/// Restarts the computer immediately.
/// </summary>
internal sealed class RestartHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public RestartHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("shutdown", "/r /t 0"))
        {
            _context.Log.Info("已发起重启。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("重启失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_039.CurrentValue));
    }
}

/// <summary>
/// 清空回收站。
/// Empties the recycle bin.
/// </summary>
internal sealed class EmptyRecycleBinHandler : ICommandHandler, IActionCommandHandler
{
    private const uint NoConfirmation = 0x00000001;
    private const uint NoProgressUi = 0x00000002;
    private const uint NoSound = 0x00000004;

    private readonly IPluginContext _context;

    public EmptyRecycleBinHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        try
        {
            var result = SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmation | NoProgressUi | NoSound);
            if (result == 0)
            {
                _context.Log.Info("回收站已清空。");
                return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_038.CurrentValue));
            }

            _context.Log.Warn($"清空回收站返回错误码 {result}。");
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(
                string.Format(Strings.systemtools_system_tools_plugin_037.CurrentValue, result)));
        }
        catch (Exception ex)
        {
            _context.Log.Error("清空回收站失败。", ex);
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_036.CurrentValue));
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);
}

/// <summary>
/// 打开回收站。
/// Opens the recycle bin.
/// </summary>
internal sealed class OpenRecycleBinHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenRecycleBinHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("explorer.exe", "shell:RecycleBinFolder"))
        {
            _context.Log.Info("已打开回收站。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("打开回收站失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_035.CurrentValue));
    }
}

/// <summary>
/// 打开 Windows 设置。
/// Opens Windows Settings.
/// </summary>
internal sealed class OpenWindowsSettingsHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenWindowsSettingsHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("ms-settings:"))
        {
            _context.Log.Info("已打开 Windows 设置。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("打开 Windows 设置失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_034.CurrentValue));
    }
}

/// <summary>
/// 打开控制面板。
/// Opens Control Panel.
/// </summary>
internal sealed class OpenControlPanelHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenControlPanelHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("control.exe"))
        {
            _context.Log.Info("已打开控制面板。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("打开控制面板失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_033.CurrentValue));
    }
}

/// <summary>
/// 打开任务管理器。
/// Opens Task Manager.
/// </summary>
internal sealed class OpenTaskManagerHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenTaskManagerHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("taskmgr.exe"))
        {
            _context.Log.Info("已打开任务管理器。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("打开任务管理器失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_032.CurrentValue));
    }
}

/// <summary>
/// 打开服务管理器。
/// Opens the Services manager.
/// </summary>
internal sealed class OpenServicesHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenServicesHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("services.msc"))
        {
            _context.Log.Info("已打开服务管理器。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("打开服务管理器失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_031.CurrentValue));
    }
}

/// <summary>
/// 打开设备管理器。
/// Opens Device Manager.
/// </summary>
internal sealed class OpenDeviceManagerHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenDeviceManagerHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("devmgmt.msc"))
        {
            _context.Log.Info("已打开设备管理器。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("打开设备管理器失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_030.CurrentValue));
    }
}

/// <summary>
/// 打开环境变量编辑器。
/// Opens the environment variables editor.
/// </summary>
internal sealed class OpenEnvVarsHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenEnvVarsHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        if (ShellStart.Start("rundll32.exe", "sysdm.cpl,EditEnvironmentVariables"))
        {
            _context.Log.Info("已打开环境变量编辑器。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn("打开环境变量编辑器失败。");
        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_029.CurrentValue));
    }
}

/// <summary>
/// 重启资源管理器：结束 explorer.exe 后重新启动。
/// Restarts File Explorer: kills explorer.exe and starts it again.
/// </summary>
internal sealed class RestartExplorerHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public RestartExplorerHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("explorer"))
            {
                using (process)
                {
                    try
                    {
                        process.Kill(entireProcessTree: false);
                    }
                    catch (Exception ex)
                    {
                        // 单个 explorer 进程结束失败时继续处理其余进程，避免句柄泄漏。
                        // Continue with the remaining explorer processes and always dispose the handle.
                        _context.Log.Warn($"结束 explorer.exe 进程失败：{ex.Message}");
                    }
                }
            }

            if (!ShellStart.Start("explorer.exe"))
            {
                _context.Log.Warn("重启资源管理器失败：无法重新启动 explorer.exe。");
                return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_028.CurrentValue));
            }

            _context.Log.Info("已重启资源管理器。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }
        catch (Exception ex)
        {
            _context.Log.Error("重启资源管理器失败。", ex);
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_027.CurrentValue));
        }
    }
}

/// <summary>
/// 打开临时文件夹。
/// Opens the temporary files folder.
/// </summary>
internal sealed class OpenTempHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenTempHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        var temp = Path.GetTempPath();
        _context.Log.Info($"已打开临时文件夹 {temp}。");
        return Task.FromResult<CommandAction>(new CommandAction.OpenPath(temp));
    }
}

/// <summary>
/// 在资源管理器中定位 hosts 文件。
/// Reveals the hosts file in File Explorer.
/// </summary>
internal sealed class OpenHostsHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public OpenHostsHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        var hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
        _context.Log.Info($"定位 hosts 文件 {hosts}。");
        return Task.FromResult<CommandAction>(
            File.Exists(hosts)
                ? new CommandAction.ShowInFolder(hosts)
                : new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_026.CurrentValue)
        );
    }
}

/// <summary>
/// 刷新 DNS 缓存。
/// Flushes the DNS cache.
/// </summary>
internal sealed class FlushDnsHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;

    public FlushDnsHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        try
        {
            using var process = Process.Start(
                new ProcessStartInfo("ipconfig", "/flushdns")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.GetEncoding(0),
                }
            );
            var output = process is null
                ? string.Empty
                : process.StandardOutput.ReadToEnd().Trim();
            process?.WaitForExit(3000);

            var success = process is not null && process.HasExited && process.ExitCode == 0;
            var summary = success
                ? string.Join(
                    " ",
                    output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1..]
                )
                : Strings.systemtools_system_tools_plugin_025.CurrentValue;
            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = Strings.systemtools_system_tools_plugin_024.CurrentValue;
            }

            _context.Log.Info($"刷新 DNS 缓存：{summary}");
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(summary));
        }
        catch (Exception ex)
        {
            _context.Log.Error("刷新 DNS 缓存失败。", ex);
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_023.CurrentValue));
        }
    }
}

/// <summary>
/// “本机 IP”结果命令：列出计算机名与本机 IPv4 地址，选中即复制。
/// The "local IP" results command: lists the machine name and local IPv4 addresses; selecting one copies it.
/// </summary>
internal sealed class IpInfoHandler : ICommandHandler, IResultsCommandHandler
{
    private readonly IPluginContext _context;

    public IpInfoHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        var host = NetworkInfo.GetHostName();
        var items = new List<CommandResultItem>
        {
            new()
            {
                Id = "host",
                Title = host,
                Subtitle = Strings.systemtools_system_tools_plugin_022.CurrentValue,
                Icon = IconSpec.FromEmoji("🖥"),
            },
        };
        items.AddRange(NetworkInfo.GetAdapterInfos()
            .SelectMany(adapter => adapter.IPv4Addresses.Select((address, index) => new CommandResultItem
            {
                Id = $"ip-{adapter.Id}-{index}",
                Title = address,
                Subtitle = string.Format(
                    Strings.systemtools_system_tools_plugin_021.CurrentValue,
                    adapter.Name),
                Icon = IconSpec.FromEmoji("🌐"),
            })));

        if (items.Count == 1)
        {
            items.Add(new CommandResultItem
            {
                Id = "none",
                Title = Strings.systemtools_system_tools_plugin_020.CurrentValue,
                Subtitle = Strings.systemtools_system_tools_plugin_019.CurrentValue,
                Icon = IconSpec.FromEmoji("⚠"),
            });
        }

        return Task.FromResult<IReadOnlyList<CommandResultItem>>(items);
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        if (itemId == "host")
        {
            var host = NetworkInfo.GetHostName();
            _context.Log.Info($"复制计算机名 {host}。");
            return Task.FromResult<CommandAction>(new CommandAction.CopyText(host));
        }

        // ip-<adapterId>-<index>：定位适配器后取对应 IPv4 地址。
        // ip-<adapterId>-<index>: locate the adapter, then take the IPv4 address at the index.
        if (itemId.StartsWith("ip-", StringComparison.Ordinal))
        {
            var rest = itemId.AsSpan("ip-".Length);
            var separator = rest.LastIndexOf('-');
            if (separator > 0
                && int.TryParse(rest[(separator + 1)..], out var index)
                && int.TryParse(rest[..separator], out var adapterId))
            {
                var adapter = NetworkInfo.GetAdapterInfos().FirstOrDefault(a => a.Id == adapterId);
                if (adapter is not null && index < adapter.IPv4Addresses.Count)
                {
                    _context.Log.Info($"复制 IP 地址 {adapter.IPv4Addresses[index]}。");
                    return Task.FromResult<CommandAction>(new CommandAction.CopyText(adapter.IPv4Addresses[index]));
                }
            }
        }

        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(null));
    }
}

/// <summary>
/// “网卡 MAC”结果命令：列出活动适配器的 MAC 地址，选中即复制。
/// The "adapter MAC" results command: lists MAC addresses of operational adapters; selecting one copies it.
/// </summary>
internal sealed class MacInfoHandler : ICommandHandler, IResultsCommandHandler
{
    private readonly IPluginContext _context;

    public MacInfoHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        var items = NetworkInfo.GetAdapterInfos()
            .Where(adapter => adapter.Mac.Length > 0)
            .Select(adapter => new CommandResultItem
            {
                Id = $"mac-{adapter.Id}",
                Title = adapter.Mac,
                Subtitle = string.Format(
                    Strings.systemtools_system_tools_plugin_018.CurrentValue,
                    adapter.Name),
                Icon = IconSpec.FromEmoji("🌐"),
            })
            .ToList();

        if (items.Count == 0)
        {
            items.Add(new CommandResultItem
            {
                Id = "none",
                Title = Strings.systemtools_system_tools_plugin_017.CurrentValue,
                Subtitle = Strings.systemtools_system_tools_plugin_016.CurrentValue,
                Icon = IconSpec.FromEmoji("⚠"),
            });
        }

        return Task.FromResult<IReadOnlyList<CommandResultItem>>(items);
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        if (itemId.StartsWith("mac-", StringComparison.Ordinal)
            && int.TryParse(itemId.AsSpan("mac-".Length), out var adapterId))
        {
            var adapter = NetworkInfo.GetAdapterInfos().FirstOrDefault(a => a.Id == adapterId);
            if (adapter is not null)
            {
                _context.Log.Info($"复制 MAC 地址 {adapter.Mac}。");
                return Task.FromResult<CommandAction>(new CommandAction.CopyText(adapter.Mac));
            }
        }

        return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(null));
    }
}

/// <summary>
/// “磁盘空间”结果命令：列出可用磁盘的容量与剩余空间，选中即在资源管理器中打开。
/// The "disk space" results command: lists ready drives with capacity and free space; selecting one opens it.
/// </summary>
internal sealed class DiskSpaceHandler : ICommandHandler, IResultsCommandHandler
{
    private readonly IPluginContext _context;

    public DiskSpaceHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        var items = new List<CommandResultItem>();
        foreach (var drive in DriveQuery.GetReadyDrives())
        {
            ulong total;
            ulong free;
            try
            {
                total = (ulong)drive.TotalSize;
                free = (ulong)drive.AvailableFreeSpace;
            }
            catch (IOException)
            {
                // 枚举与读取之间磁盘被弹出或断开。
                // The drive was ejected or disconnected between enumeration and reading.
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            var used = total > free ? total - free : 0;
            var percent = SystemInfoFormat.Percent(used, total);
            items.Add(new CommandResultItem
            {
                Id = drive.Name,
                Title = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                    ? drive.Name.TrimEnd('\\')
                    : $"{drive.Name.TrimEnd('\\')} {drive.VolumeLabel}",
                Subtitle = string.Format(
                    Strings.systemtools_system_tools_plugin_015.CurrentValue,
                    SystemInfoFormat.Bytes(used),
                    SystemInfoFormat.Bytes(total),
                    SystemInfoFormat.Bytes(free),
                    percent),
                Icon = IconSpec.FromEmoji("💾"),

                // 固定磁盘排在可移动/网络磁盘之前，同一类里保持驱动器顺序。
                // Fixed drives come before removable/network drives; drives keep their order within a class.
                Score = drive.DriveType == DriveType.Fixed ? 1 : 0.5,
            });
        }

        if (items.Count == 0)
        {
            items.Add(new CommandResultItem
            {
                Id = "none",
                Title = Strings.systemtools_system_tools_plugin_014.CurrentValue,
                Subtitle = Strings.systemtools_system_tools_plugin_013.CurrentValue,
                Icon = IconSpec.FromEmoji("⚠"),
            });
        }

        return Task.FromResult<IReadOnlyList<CommandResultItem>>(items);
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        if (Directory.Exists(itemId))
        {
            _context.Log.Info($"已打开磁盘 {itemId}。");
            return Task.FromResult<CommandAction>(new CommandAction.OpenPath(itemId));
        }

        _context.Log.Warn($"磁盘不可用：{itemId}。");
        return Task.FromResult<CommandAction>(
            new CommandAction.KeepOpen(Strings.systemtools_system_tools_plugin_012.CurrentValue));
    }
}

/// <summary>
/// “系统概览”结果命令：版本、开机时长、物理内存、处理器与计算机名，选中即复制。
/// The "system summary" results command: version, uptime, physical memory, processors, and machine name; selecting one copies it.
/// </summary>
internal sealed class SystemSummaryHandler : ICommandHandler, IResultsCommandHandler
{
    private readonly IPluginContext _context;

    public SystemSummaryHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input) =>
        Task.FromResult<IReadOnlyList<CommandResultItem>>(BuildRows());

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        var row = BuildRows().FirstOrDefault(item => item.Id == itemId);
        if (row is null)
        {
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(null));
        }

        _context.Log.Info($"复制系统信息 {itemId}：{row.Title}。");
        return Task.FromResult<CommandAction>(new CommandAction.CopyText(row.Title));
    }

    private static List<CommandResultItem> BuildRows()
    {
        var arch = Environment.Is64BitOperatingSystem ? "64" : "32";
        var copyHint = Strings.systemtools_system_tools_plugin_011.CurrentValue;
        var rows = new List<CommandResultItem>
        {
            new()
            {
                Id = "version",
                Title = SystemInfoFormat.WindowsVersion(Environment.OSVersion.Version.Build),
                Subtitle = string.Format(Strings.systemtools_system_tools_plugin_010.CurrentValue, arch, copyHint),
                Icon = IconSpec.FromEmoji("💻"),
            },
            new()
            {
                Id = "uptime",
                Title = SystemInfoFormat.Uptime(TimeSpan.FromMilliseconds(Environment.TickCount64)),
                Subtitle = string.Format(Strings.systemtools_system_tools_plugin_009.CurrentValue, copyHint),
                Icon = IconSpec.FromEmoji("⏱"),
            },
        };

        if (PhysicalMemoryInfo.TryGet() is { } memory)
        {
            var used = memory.Total > memory.Available ? memory.Total - memory.Available : 0;
            rows.Add(new CommandResultItem
            {
                Id = "memory",
                Title = SystemInfoFormat.Bytes(memory.Total),
                Subtitle = string.Format(
                    Strings.systemtools_system_tools_plugin_008.CurrentValue,
                    SystemInfoFormat.Bytes(used),
                    SystemInfoFormat.Percent(used, memory.Total),
                    copyHint),
                Icon = IconSpec.FromEmoji("🧠"),
            });
        }

        rows.Add(new CommandResultItem
        {
            Id = "cpu",
            Title = string.Format(Strings.systemtools_system_tools_plugin_007.CurrentValue, Environment.ProcessorCount),
            Subtitle = string.Format(Strings.systemtools_system_tools_plugin_006.CurrentValue, copyHint),
            Icon = IconSpec.FromEmoji("⚙"),
        });
        rows.Add(new CommandResultItem
        {
            Id = "host",
            Title = NetworkInfo.GetHostName(),
            Subtitle = string.Format(Strings.systemtools_system_tools_plugin_005.CurrentValue, copyHint),
            Icon = IconSpec.FromEmoji("🖥"),
        });

        return rows;
    }
}

/// <summary>
/// 可用磁盘枚举：只返回已就绪、有根目录的驱动器（排除内存盘）。
/// Ready-drive enumeration: only drives that are ready and have a root directory (memory disks excluded).
/// </summary>
internal static class DriveQuery
{
    /// <summary>
    /// 枚举可用磁盘；查询失败时返回空列表。
    /// Enumerates ready drives; returns an empty list when the query fails.
    /// </summary>
    /// <returns>
    /// 按驱动器名排序的磁盘列表。
    /// The drive list sorted by drive name.
    /// </returns>
    public static IReadOnlyList<DriveInfo> GetReadyDrives()
    {
        try
        {
            return DriveInfo
                .GetDrives()
                .Where(static drive =>
                {
                    try
                    {
                        return drive.IsReady
                            && drive.DriveType is not (DriveType.NoRootDirectory or DriveType.Ram);
                    }
                    catch (IOException)
                    {
                        return false;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return false;
                    }
                })
                .OrderBy(static drive => drive.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }
}

/// <summary>
/// 物理内存总量与可用量。
/// Total and available physical memory.
/// </summary>
internal static class PhysicalMemoryInfo
{
    /// <summary>
    /// 读取物理内存；不可用时返回 <see langword="null"/>。
    /// Reads physical memory usage, or <see langword="null"/> when it is unavailable.
    /// </summary>
    /// <returns>
    /// 总量与可用量。
    /// The total and available amounts.
    /// </returns>
    public static (ulong Total, ulong Available)? TryGet()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0)
            {
                return null;
            }

            return (status.TotalPhysical, status.AvailablePhysical);
        }
        catch (Exception)
        {
            // 极端情况下（受限环境、API 缺失）按不可用处理。
            // Treat failures as unavailable in restricted environments or when the API is missing.
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}

/// <summary>
/// “系统设置页面”结果命令：列出常用的 ms-settings 页面，选中即打开。
/// The "settings pages" results command: lists common ms-settings pages; selecting one opens it.
/// </summary>
internal sealed class SysPagesHandler : ICommandHandler, IResultsCommandHandler
{
    private static readonly SettingPage[] Pages =
    [
        new("display", () => Strings.systemtools_settings_display_title.CurrentValue, () => Strings.systemtools_settings_display_subtitle.CurrentValue, "ms-settings:display"),
        new("sound", () => Strings.systemtools_settings_sound_title.CurrentValue, () => Strings.systemtools_settings_sound_subtitle.CurrentValue, "ms-settings:sound"),
        new("bluetooth", () => Strings.systemtools_settings_bluetooth_title.CurrentValue, () => Strings.systemtools_settings_bluetooth_subtitle.CurrentValue, "ms-settings:bluetooth"),
        new("network", () => Strings.systemtools_settings_network_title.CurrentValue, () => Strings.systemtools_settings_network_subtitle.CurrentValue, "ms-settings:network"),
        new("power", () => Strings.systemtools_settings_power_title.CurrentValue, () => Strings.systemtools_settings_power_subtitle.CurrentValue, "ms-settings:powersleep"),
        new("apps", () => Strings.systemtools_settings_apps_title.CurrentValue, () => Strings.systemtools_settings_apps_subtitle.CurrentValue, "ms-settings:appsfeatures"),
        new("defaultapps", () => Strings.systemtools_settings_defaultapps_title.CurrentValue, () => Strings.systemtools_settings_defaultapps_subtitle.CurrentValue, "ms-settings:defaultapps"),
        new("storage", () => Strings.systemtools_settings_storage_title.CurrentValue, () => Strings.systemtools_settings_storage_subtitle.CurrentValue, "ms-settings:storagesense"),
        new("date", () => Strings.systemtools_settings_date_title.CurrentValue, () => Strings.systemtools_settings_date_subtitle.CurrentValue, "ms-settings:dateandtime"),
        new("update", () => Strings.systemtools_settings_update_title.CurrentValue, () => Strings.systemtools_settings_update_subtitle.CurrentValue, "ms-settings:windowsupdate"),
        new("privacy", () => Strings.systemtools_settings_privacy_title.CurrentValue, () => Strings.systemtools_settings_privacy_subtitle.CurrentValue, "ms-settings:privacy"),
        new("about", () => Strings.systemtools_settings_about_title.CurrentValue, () => Strings.systemtools_settings_about_subtitle.CurrentValue, "ms-settings:about"),
    ];

    private readonly IPluginContext _context;

    public SysPagesHandler(IPluginContext context)
    {
        _context = context;
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        IReadOnlyList<CommandResultItem> items = Pages
            .Select(page => new CommandResultItem
            {
                Id = page.Id,
                Title = page.Title(),
                Subtitle = string.Format(
                    Strings.systemtools_system_tools_plugin_004.CurrentValue,
                    page.Subtitle()),
                Icon = IconSpec.FromEmoji("⚙"),
            })
            .ToList();
        return Task.FromResult(items);
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        var page = Pages.FirstOrDefault(p => p.Id == itemId);
        if (page is null)
        {
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(null));
        }

        if (ShellStart.Start(page.Uri))
        {
            _context.Log.Info($"已打开设置页面：{page.Id}。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        var title = page.Title();
        _context.Log.Warn($"打开设置页面失败：{page.Id}。");
        return Task.FromResult<CommandAction>(
            new CommandAction.KeepOpen(
                string.Format(
                    Strings.systemtools_system_tools_plugin_003.CurrentValue,
                    title)));
    }

    private sealed record SettingPage(
        string Id,
        Func<string> Title,
        Func<string> Subtitle,
        string Uri);
}

/// <summary>
/// 通用 Shell 动作处理器：一条命令对应一次进程启动。
/// A generic shell action handler: one command maps to one process start.
/// </summary>
internal sealed class ShellActionHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;
    private readonly string _fileName;
    private readonly string? _arguments;
    private readonly Func<string> _displayName;
    private readonly bool _useUserProfile;

    private string DisplayName => _displayName();

    private ShellActionHandler(
        IPluginContext context,
        string fileName,
        string? arguments,
        Func<string> displayName,
        bool useUserProfile
    )
    {
        _context = context;
        _fileName = fileName;
        _arguments = arguments;
        _displayName = displayName;
        _useUserProfile = useUserProfile;
    }

    public static ShellActionHandler Terminal(
        IPluginContext context,
        string fileName,
        Func<string> displayName) =>
        new(context, fileName, null, displayName, useUserProfile: true);

    public static ShellActionHandler Simple(
        IPluginContext context,
        string fileName,
        Func<string> displayName) =>
        new(context, fileName, null, displayName, useUserProfile: false);

    public static ShellActionHandler Simple(
        IPluginContext context,
        string fileName,
        string arguments,
        Func<string> displayName) =>
        new(context, fileName, arguments, displayName, useUserProfile: false);

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        var workingDirectory = _useUserProfile
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : null;
        if (ShellStart.Start(_fileName, _arguments, workingDirectory))
        {
            _context.Log.Info($"已打开{DisplayName}。");
            return Task.FromResult<CommandAction>(new CommandAction.Hide());
        }

        _context.Log.Warn($"打开{DisplayName}失败。");
        return Task.FromResult<CommandAction>(
            new CommandAction.KeepOpen(string.Format(Strings.systemtools_system_tools_plugin_001.CurrentValue, DisplayName)));
    }
}

/// <summary>
/// 以系统默认方式启动进程的小工具。
/// A small helper that starts processes with the system default handler.
/// </summary>
internal static class ShellStart
{
    /// <summary>
    /// 启动进程；失败时返回 <see langword="false"/> 而不抛出异常。
    /// Starts a process; returns <see langword="false"/> instead of throwing when it fails.
    /// </summary>
    /// <param name="fileName">
    /// 要启动的文件、命令或协议地址。
    /// The file, command, or protocol address to start.
    /// </param>
    /// <param name="arguments">
    /// 可选参数；为 <see langword="null"/> 时不传参数。
    /// Optional arguments; not passed when <see langword="null"/>.
    /// </param>
    /// <param name="workingDirectory">
    /// 可选工作目录；为 <see langword="null"/> 时使用默认值。
    /// Optional working directory; the default is used when <see langword="null"/>.
    /// </param>
    /// <returns>
    /// 启动成功时为 <see langword="true"/>。
    /// <see langword="true"/> when the process starts.
    /// </returns>
    public static bool Start(string fileName, string? arguments = null, string? workingDirectory = null)
    {
        try
        {
            var info = new ProcessStartInfo(fileName)
            {
                UseShellExecute = true,
            };
            if (arguments is not null)
            {
                info.Arguments = arguments;
            }

            if (workingDirectory is not null)
            {
                info.WorkingDirectory = workingDirectory;
            }

            return Process.Start(info) is not null;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// 主机名与网卡信息查询。
/// Host name and network adapter information lookup.
/// </summary>
internal static class NetworkInfo
{
    /// <summary>
    /// 一条网卡信息记录。
    /// One network adapter entry.
    /// </summary>
    /// <param name="Id">
    /// 适配器在本次枚举中的序号。
    /// The ordinal of the adapter within one enumeration.
    /// </param>
    /// <param name="Name">
    /// 适配器名称。
    /// The adapter name.
    /// </param>
    /// <param name="Mac">
    /// 冒号分隔的 MAC 地址；不可用时为空字符串。
    /// The colon-separated MAC address; an empty string when unavailable.
    /// </param>
    /// <param name="IPv4Addresses">
    /// 该适配器上的 IPv4 地址文本列表。
    /// The IPv4 address texts on the adapter.
    /// </param>
    public sealed record AdapterInfo(int Id, string Name, string Mac, IReadOnlyList<string> IPv4Addresses);

    /// <summary>
    /// 获取本机计算机名。
    /// Gets the local machine name.
    /// </summary>
    /// <returns>
    /// 计算机名。
    /// The machine name.
    /// </returns>
    public static string GetHostName() => Dns.GetHostName();

    /// <summary>
    /// 获取所有处于活动状态的适配器信息，排除环回与隧道。
    /// Gets information on all operational adapters, excluding loopback and tunnels.
    /// </summary>
    /// <returns>
    /// 按名称排序的适配器列表。
    /// The adapter list sorted by name.
    /// </returns>
    public static IReadOnlyList<AdapterInfo> GetAdapterInfos()
    {
        var results = new List<AdapterInfo>();

        try
        {
            var index = 0;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var mac = adapter.GetPhysicalAddress()
                    .ToString()
                    .ToUpperInvariant();
                if (mac.Length > 0)
                {
                    var pairs = Enumerable
                        .Range(0, mac.Length / 2)
                        .Select(i => mac.Substring(i * 2, 2));
                    mac = string.Join(":", pairs);
                }

                var addresses = adapter.GetIPProperties().UnicastAddresses
                    .Where(info => info.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(info => info.Address)
                    .Distinct()
                    .Select(info => info.ToString())
                    .ToList();

                results.Add(new AdapterInfo(index++, adapter.Name, mac, addresses));
            }
        }
        catch (Exception)
        {
            // 网络信息不可用时返回已收集的结果。
            // Return what has been collected when network information is unavailable.
        }

        return results.OrderBy(adapter => adapter.Name, StringComparer.CurrentCulture).ToList();
    }
}



