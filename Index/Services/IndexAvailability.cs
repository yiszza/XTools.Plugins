using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Index.Client;
using Index.Localization;

namespace Index.Services;

internal sealed record IndexProbe(
    bool Reachable,
    string? PipeName,
    IndexStatus? Status,
    string? Error)
{
    public static IndexProbe Offline(string error) => new(false, null, null, error);
}

internal enum IndexLaunchOutcome
{
    Started,
    ExecutableMissing,
    StartFailed,
    AuthorizationCancelled,
    LaunchFailed,
}

internal readonly record struct IndexLaunchResult(
    bool Started,
    IndexLaunchOutcome Outcome,
    string? Detail = null)
{
    public string Message => Outcome switch
    {
        IndexLaunchOutcome.Started => Strings.launch_requested.CurrentValue,
        IndexLaunchOutcome.ExecutableMissing => Strings.launch_executable_missing.CurrentValue,
        IndexLaunchOutcome.StartFailed => Strings.launch_failed.CurrentValue,
        IndexLaunchOutcome.AuthorizationCancelled => Strings.launch_cancelled.CurrentValue,
        _ => string.Format(CultureInfo.CurrentCulture, Strings.launch_error.CurrentValue, Detail ?? string.Empty),
    };
}

/// <summary>
/// 索引可用性与提权兜底。查询本身不需要管理员（Pulse 服务管道的 DACL 允许已认证用户读写），
/// 只有「把索引服务拉起来」这一步需要管理员权限。
/// </summary>
internal static class IndexAvailability
{
    public const string PulseIndexDirectory = @"C:\ProgramData\Pulse\Index";

    /// <summary>Pulse 安装根目录。</summary>
    private const string PulseRoot = @"C:\Program Files\Pulse";

    /// <summary>当前版本指针：{"directory":"AppRuntime/<hash>"}。</summary>
    private const string PulseCurrentPointer = "app-current.json";

    private const string PulseIndexExecutableName = "Pulse.Index.exe";

    /// <summary>找不到时给用户看的路径提示。</summary>
    public const string PulseIndexExecutableHint = @"C:\Program Files\Pulse\AppRuntime\<current version>\Pulse.Index.exe";

    /// <summary>
    /// 让 Pulse 自己把索引服务拉到应有状态（已安装则启动，未安装则安装）。
    /// 不传 --service：那是 SCM 注册的服务入口，由服务控制管理器调用，
    /// 插件自己跑一遍只会抢管道（Pulse 里有「pipe first-instance busy」的保护）。
    /// </summary>
    private const string EnsureServiceStateSwitch = "--ensure-service-state";

    public static IndexProbe Probe(int timeoutMs = 900, CancellationToken cancellationToken = default)
    {
        try
        {
            var status = IndexPipe.QueryStatus(timeoutMs, cancellationToken: cancellationToken);
            return new IndexProbe(true, status.PipeName, status, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IndexServiceUnavailableException ex)
        {
            return IndexProbe.Offline(ex.Message);
        }
        catch (Exception ex)
        {
            return IndexProbe.Offline($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    public static Task<IndexProbe> ProbeAsync(int timeoutMs = 900, CancellationToken cancellationToken = default) =>
        Task.Run(() => Probe(timeoutMs, cancellationToken), cancellationToken);

    // ---------------------------------------------------------------- Pulse 索引服务

    /// <summary>插件自带的 Pulse.Index.exe 副本所在子目录。</summary>
    private const string BundledPulseFolder = "PulseIndex";

    /// <summary>
    /// 定位 Pulse.Index.exe，顺序为：已安装的当前版本 → 已安装的任意版本 → 插件自带副本。
    /// 优先用已安装的那份：--ensure-service-state 会把服务注册到它自己的路径，
    /// 指向插件目录的话，插件一更新或卸载，服务就跟着失效；而且版本要跟着 Pulse 走。
    /// </summary>
    public static string? ResolvePulseIndexExecutable(string pluginDirectory)
    {
        try
        {
            var pointer = Path.Combine(PulseRoot, PulseCurrentPointer);
            if (File.Exists(pointer))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(pointer));
                if (document.RootElement.TryGetProperty("directory", out var directory) &&
                    directory.GetString() is { Length: > 0 } relative)
                {
                    var resolved = Path.Combine(
                        PulseRoot,
                        relative.Replace('/', Path.DirectorySeparatorChar),
                        PulseIndexExecutableName);

                    if (File.Exists(resolved))
                    {
                        return resolved;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 指针不可用就走扫描。
        }

        try
        {
            var runtime = Path.Combine(PulseRoot, "AppRuntime");
            if (Directory.Exists(runtime))
            {
                var installed = Directory.EnumerateFiles(runtime, PulseIndexExecutableName, SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();

                if (installed is not null)
                {
                    return installed;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 装到别处或目录不可读：还有自带副本。
        }

        var bundled = Path.Combine(pluginDirectory, BundledPulseFolder, PulseIndexExecutableName);
        return File.Exists(bundled) ? bundled : null;
    }

    public static bool PulseIndexAvailable(string pluginDirectory) =>
        ResolvePulseIndexExecutable(pluginDirectory) is not null;

    /// <summary>
    /// 用 runas 提权运行 Pulse 自己的 Pulse.Index.exe，由它把索引服务拉起来。
    /// 同一用户、更高权限：服务建好管道后带显式 DACL，标准权限的插件可以直接连上去查询。
    /// </summary>
    public static IndexLaunchResult LaunchPulseIndex(string pluginDirectory)
    {
        var executable = ResolvePulseIndexExecutable(pluginDirectory);
        if (executable is null)
        {
            return new IndexLaunchResult(false, IndexLaunchOutcome.ExecutableMissing);
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = EnsureServiceStateSwitch,
            });

            return process is null
                ? new IndexLaunchResult(false, IndexLaunchOutcome.StartFailed)
                : new IndexLaunchResult(true, IndexLaunchOutcome.Started);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new IndexLaunchResult(false, IndexLaunchOutcome.AuthorizationCancelled);
        }
        catch (Exception ex)
        {
            return new IndexLaunchResult(false, IndexLaunchOutcome.LaunchFailed, ex.Message);
        }
    }
}
