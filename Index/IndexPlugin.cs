using XTools.Contracts;
using Index.Localization;
using Index.Services;

namespace Index;

/// <summary>
/// 文件搜索插件入口。查询走本机 NTFS 全盘索引：连接 Pulse 索引服务的命名管道，
/// 插件加载期间保持一条独立连接，避免服务空闲退出。
/// </summary>
public sealed class IndexPlugin : IPlugin
{
    private IPluginContext? _context;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Task _connection = Task.CompletedTask;
    private int _disposed;

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_context is not null)
            {
                throw new InvalidOperationException(Strings.plugin_already_initialized.CurrentValue);
            }

            Volatile.Write(ref _context, context);
            _connection = Task.Run(() => IndexKeepAlive.RunAsync(context.Log.Warn, _lifetime.Token));
        }

        context.Log.Info("文件搜索插件已加载（索引查询不要求提权）。");
        return Task.CompletedTask;
    }

    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(IndexPlugin));
        }

        var context = Volatile.Read(ref _context)
            ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);

        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["search"] = new Handlers.FileSearchHandler(context),
            ["status"] = new Handlers.IndexStatusHandler(context),
        };
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Volatile.Write(ref _context, null);
        }

        _lifetime.Cancel();
        try { await _connection.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _lifetime.Dispose(); }
    }
}
