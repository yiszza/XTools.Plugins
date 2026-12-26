using System.IO.Pipes;
using System.Runtime.InteropServices;
using Index.Protocol;

namespace Index.Services;

internal static class IndexKeepAlive
{
    public static async Task RunAsync(Action<string> warn, CancellationToken token)
    {
        var buffer = new byte[4096];
        var retrySeconds = 1;
        var warned = false;
        long nextStart = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", IndexWire.PipeName,
                    PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(200, token).ConfigureAwait(false);
                }
                catch (TimeoutException) when (Environment.TickCount64 >= nextStart)
                {
                    token.ThrowIfCancellationRequested();
                    nextStart = Environment.TickCount64 + 30000;
                    var error = StartInstalledService();
                    if (error != 0 && error != 1056) // ERROR_SERVICE_ALREADY_RUNNING
                        throw new IOException($"启动 PulseIndex 失败，Windows 错误码 {error}");
                    await pipe.ConnectAsync(3000, token).ConfigureAwait(false);
                }

                // Pulse 1.0.64 会在没有普通客户端时空闲退出。读取广播也能及时发现断线。
                warned = false;
                retrySeconds = 1;
                nextStart = 0;
                while (await pipe.ReadAsync(buffer, token).ConfigureAwait(false) != 0) { }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                if (!warned && !token.IsCancellationRequested)
                    warn($"索引常驻连接不可用，将自动重试。{ex.Message}");
                warned = true;
            }

            await Task.Delay(TimeSpan.FromSeconds(retrySeconds), token).ConfigureAwait(false);
            retrySeconds = Math.Min(10, retrySeconds * 2);
        }
    }

    // 只请求启动已有服务，不安装服务、不修改 Pulse 的搜索开关。
    private static int StartInstalledService()
    {
        const uint ScManagerConnect = 0x0001, ServiceStart = 0x0010;
        var manager = OpenSCManagerW(null, null, ScManagerConnect);
        if (manager == 0) return Marshal.GetLastPInvokeError();
        try
        {
            var service = OpenServiceW(manager, "PulseIndex", ServiceStart);
            if (service == 0) return Marshal.GetLastPInvokeError();
            try
            {
                return StartServiceW(service, 0, 0) ? 0 : Marshal.GetLastPInvokeError();
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenServiceW(nint manager, string name, uint access);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool StartServiceW(nint service, uint count, nint args);

    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(nint handle);
}
