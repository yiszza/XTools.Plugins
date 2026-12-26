using XTools.Contracts;
using Todo.Services;
using Todo.Views;
using Todo.Localization;

namespace Todo;

/// <summary>
/// 待办事项与提醒插件入口：初始化时建立插件级存储、提醒窗口通知器与后台调度器，
/// 提供「待办列表」界面命令（tasks）；调度不依赖面板是否打开。
/// </summary>
public sealed class TodoPlugin : IPlugin
{
    private readonly TimeProvider _timeProvider;
    private IPluginContext? _context;
    private TodoStore? _store;
    private AvaloniaReminderNotifier? _notifier;
    private ReminderScheduler? _scheduler;
    private CancellationTokenSource? _lifetimeCts;
    private int _initialized;
    private int _disposed;

    public TodoPlugin()
        : this(TimeProvider.System)
    {
    }

    internal TodoPlugin(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    internal TodoStore? Store => _store;

    internal ReminderScheduler? Scheduler => _scheduler;

    internal AvaloniaReminderNotifier? Notifier => _notifier;

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(TodoPlugin));
        }

        if (Interlocked.Exchange(ref _initialized, 1) != 0)
        {
            throw new InvalidOperationException(Strings.plugin_already_initialized.CurrentValue);
        }

        var cts = new CancellationTokenSource();
        TodoStore? store = null;
        AvaloniaReminderNotifier? notifier = null;
        try
        {
            store = new TodoStore(context.DataDirectory, context.Log, _timeProvider);
            notifier = new AvaloniaReminderNotifier(context, store, _timeProvider, cts.Token);
            var scheduler = new ReminderScheduler(store, notifier, _timeProvider, context.Log, cts.Token);

            _context = context;
            _store = store;
            _notifier = notifier;
            _scheduler = scheduler;
            _lifetimeCts = cts;

            // 后台加载完成后立即检查到期项，再用单个 PeriodicTimer 每 15 秒串行检查；初始化立即返回。
            scheduler.Start();
            context.Log.Info(Strings.plugin_initialized.CurrentValue);
            return Task.CompletedTask;
        }
        catch
        {
            _scheduler = null;
            _notifier = null;
            _store = null;
            _context = null;
            _lifetimeCts = null;
            cts.Cancel();
            if (notifier is not null)
            {
                try
                {
                    notifier.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                }
            }

            store?.Dispose();
            cts.Dispose();
            throw;
        }
    }

    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(TodoPlugin));
        }

        var store = _store ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);
        var scheduler = _scheduler ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);
        var context = _context ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);
        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["tasks"] = new TasksHandler(store, scheduler, _timeProvider, context),
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var log = _context?.Log;
        var cts = _lifetimeCts;
        _lifetimeCts = null;
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var scheduler = _scheduler;
        _scheduler = null;
        if (scheduler is not null)
        {
            try
            {
                await scheduler.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log?.Warn($"停止提醒调度器失败：{ex.GetType().Name}");
            }
        }

        var notifier = _notifier;
        _notifier = null;
        if (notifier is not null)
        {
            try
            {
                await notifier.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log?.Warn($"释放提醒窗口失败：{ex.GetType().Name}");
            }
        }

        try
        {
            cts?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        var store = _store;
        _store = null;
        _context = null;
        try
        {
            store?.Dispose();
        }
        catch (Exception ex)
        {
            log?.Warn($"释放待办存储失败：{ex.GetType().Name}");
        }
    }

    private sealed class TasksHandler : IUiCommandHandler, IInputMatcher
    {
        public bool CanMatch(LauncherInput input) =>
            DraftParser.HasLauncherPrefix(input.Text) || IsReminder(input.Text);

        private bool IsReminder(string text) =>
            text.Length <= TodoStore.MaxTitleLength + 32 && text.Contains(" @", StringComparison.Ordinal)
            && DraftParser.ParseDraft(text, _timeProvider) is { Kind: DraftKind.Ok, LocalRemindDateTime: not null };

        private readonly TodoStore _store;
        private readonly ReminderScheduler _scheduler;
        private readonly TimeProvider _timeProvider;
        private readonly IPluginContext _pluginContext;

        public TasksHandler(
            TodoStore store,
            ReminderScheduler scheduler,
            TimeProvider timeProvider,
            IPluginContext pluginContext)
        {
            _store = store;
            _scheduler = scheduler;
            _timeProvider = timeProvider;
            _pluginContext = pluginContext;
        }

        public ILayout? CreateLayout(ILayoutContext context, LauncherInput input)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (input is null || !input.IsTextOnly)
            {
                return null;
            }

            // 只预填草稿：这里不写入任何任务；只有用户在面板里按新增或在标题框按 Enter 才保存。
            var argument = DraftParser.TryExtractLauncherArgument(input.Text, out var parsed)
                ? parsed
                : IsReminder(input.Text) ? input.Text : string.Empty;
            return new TodoLayout(context, _store, _scheduler, _timeProvider, argument);
        }
    }
}
