using XTools.Contracts;
using Color.Capture;
using Color.Views;
using Color.Localization;

namespace Color.Services;

/// <summary>
/// 屏幕取色会话：原子抢占单会话、隐藏延时后抓屏一次、经覆盖层确认后写入剪贴板并记录历史。
/// 命令返回后流程由插件自己的可取消任务接管，不使用返回即可能取消的命令令牌作为整个会话生命周期。
/// Screen picking session: atomically claims a single session, captures once after the hide delay, confirms through the overlay,
/// writes the clipboard and records history. After the command returns, a plugin-owned cancellable task drives the flow
/// instead of the command token, which may be cancelled on return.
/// </summary>
internal sealed class PickerSession : IAsyncDisposable
{
    /// <summary>与截图插件一致的隐藏稳定延时（毫秒）。</summary>
    internal const int DefaultHideSettleMilliseconds = 320;

    internal const int DefaultTopologyPollMilliseconds = 300;
    private const int DisposeWaitMilliseconds = 2500;
    private static string BusyMessage => Strings.color_picker_session_031.CurrentValue;

    private readonly IPluginLogger _log;
    private readonly ColorStore _store;
    private readonly IPickerPresenter _presenter;
    private readonly Func<DesktopSnapshot> _capture;
    private readonly Func<string> _topologySignature;
    private readonly Func<PhysicalPoint> _cursorProvider;
    private readonly int _hideSettleMilliseconds;
    private readonly int _topologyPollMilliseconds;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _taskGate = new();

    private Task? _currentTask;
    private int _busy;
    private bool _disposed;

    public PickerSession(
        IPluginContext context,
        ColorStore store,
        IPickerPresenter presenter,
        Func<DesktopSnapshot>? capture = null,
        Func<string>? topologySignature = null,
        Func<PhysicalPoint>? cursorProvider = null,
        int hideSettleMilliseconds = DefaultHideSettleMilliseconds,
        int topologyPollMilliseconds = DefaultTopologyPollMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(context);
        _log = context.Log;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        _capture = capture ?? ScreenCapture.CaptureDesktop;
        _topologySignature = topologySignature ?? ScreenGeometry.TopologySignature;
        _cursorProvider = cursorProvider ?? ScreenGeometry.CursorPosition;
        _hideSettleMilliseconds = Math.Max(0, hideSettleMilliseconds);
        _topologyPollMilliseconds = Math.Max(20, topologyPollMilliseconds);
    }

    /// <summary>当前是否有活动取色会话。</summary>
    public bool IsActive => Volatile.Read(ref _busy) != 0;

    /// <summary>
    /// 动作命令入口：原子抢占单会话，立即返回 Hide；重复触发只返回提示，不启动新会话。
    /// Action command entry: atomically claims a single session and immediately returns Hide; repeated triggers only return a toast.
    /// </summary>
    public Task<CommandAction> StartAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.CancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref _disposed))
        {
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(
                Strings.color_picker_session_030.CurrentValue));
        }

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(BusyMessage));
        }

        var token = _lifetime.Token;
        var task = Task.Run(() => RunAsync(token), CancellationToken.None);
        lock (_taskGate)
        {
            _currentTask = task;
        }

        return Task.FromResult<CommandAction>(new CommandAction.Hide());
    }

    private async Task RunAsync(CancellationToken token)
    {
        DesktopSnapshot? snapshot = null;
        IPickerInteraction? interaction = null;
        CancellationTokenSource? topologyCts = null;
        Task? topologyTask = null;
        var copied = 0;
        try
        {
            await Task.Delay(_hideSettleMilliseconds, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            var initialTopology = _topologySignature();
            snapshot = await Task.Run(_capture, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            var cursor = _cursorProvider();
            interaction = await _presenter.ShowAsync(snapshot, cursor, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            topologyCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            topologyTask = MonitorTopologyAsync(topologyCts, initialTopology);
            var sessionToken = topologyCts.Token;

            while (true)
            {
                var choice = await interaction.NextChoiceAsync(sessionToken).ConfigureAwait(false);
                if (!choice.Confirmed)
                {
                    _log.Debug("取色已取消。");
                    return;
                }

                var format = _store.LoadFormat();
                var text = ColorCodec.Format(choice.Color, format);
                var written = false;
                try
                {
                    written = await interaction.TryWriteClipboardAsync(text, sessionToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log.Warn($"写入剪贴板失败：{ex.GetType().Name}");
                }

                if (written)
                {
                    var recent = _store.AddRecent(choice.Color);
                    copied = 1;
                    _log.Info($"取色已复制，格式 {ColorCodec.FormatName(format)}，历史 {recent.Count} 色。");
                    return;
                }

                await interaction.NotifyCopyFailedAsync(sessionToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            _log.Debug("取色会话已取消。");
        }
        catch (Exception ex)
        {
            // 日志只记录事件、计数与错误类型，不记录屏幕内容或用户原文。
            _log.Error($"屏幕取色失败：{ex.GetType().Name}");
        }
        finally
        {
            if (topologyCts is not null)
            {
                try
                {
                    topologyCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            if (topologyTask is not null)
            {
                try
                {
                    await topologyTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 拓扑检查任务随会话结束而停止。
                }
            }

            topologyCts?.Dispose();

            if (interaction is not null)
            {
                try
                {
                    await interaction.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.Warn($"释放取色覆盖层失败：{ex.GetType().Name}");
                }
            }

            snapshot?.Dispose();
            Volatile.Write(ref _busy, 0);
            lock (_taskGate)
            {
                _currentTask = null;
            }

            _log.Debug($"取色会话结束，复制 {copied} 次。");
        }
    }

    private async Task MonitorTopologyAsync(CancellationTokenSource linked, string initialSignature)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_topologyPollMilliseconds, linked.Token).ConfigureAwait(false);
                var current = _topologySignature();
                if (!string.Equals(current, initialSignature, StringComparison.Ordinal))
                {
                    _log.Info("显示拓扑已变化，结束取色会话。");
                    linked.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _log.Warn($"显示拓扑检查失败：{ex.GetType().Name}");
            try
            {
                linked.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        Task? task;
        lock (_taskGate)
        {
            task = _currentTask;
        }

        if (task is not null)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromMilliseconds(DisposeWaitMilliseconds)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _log.Warn("等待取色会话结束超时。");
            }
            catch (Exception)
            {
                // 会话内部已处理异常。
            }
        }
    }
}
