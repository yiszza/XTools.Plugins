using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using SystemTools.Localization;
using SystemTools.Services;
using SystemTools.Views;
using XTools.Contracts;

namespace SystemTools;

/// <summary>确认弹窗的本地化文案。</summary>
internal sealed record ConfirmationPrompt(string Title, string Message, string ConfirmText, string CancelText);

/// <summary>高危动作执行前的确认服务；测试可替换为桩实现。</summary>
internal interface IConfirmationService
{
    Task<bool> ConfirmAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken);
}

/// <summary>
/// 使用 AwAUI 窗口显示确认框。弹窗串行显示，取消、关闭或 Esc 都视为拒绝。
/// Shows confirmations with an AwAUI window. Dialogs are serialized; cancelling, closing, or Esc rejects.
/// </summary>
internal sealed class AwAuiConfirmationService : IConfirmationService
{
    private readonly IPluginContext _plugin;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AwAuiConfirmationService(IPluginContext plugin)
    {
        _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
    }

    public async Task<bool> ConfirmAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dispatcher = _plugin.Dispatcher;
            await dispatcher.InvokeAsync(() => ShowDialog(prompt, completion, dispatcher, cancellationToken)).ConfigureAwait(false);
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void ShowDialog(
        ConfirmationPrompt prompt,
        TaskCompletionSource<bool> completion,
        IUiDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            completion.TrySetResult(false);
            return;
        }

        PluginStyles.EnsureRegistered();
        var view = new ConfirmationDialogView
        {
            Title = prompt.Title,
            Message = prompt.Message,
            ConfirmText = prompt.ConfirmText,
            CancelText = prompt.CancelText,
        };
        var window = new Window(new WindowOptions
        {
            Title = prompt.Title,
            Size = new Size(480, 230),
            MinWidth = 400,
            MinHeight = 200,
            Resizable = false,
            ShowInTaskbar = false,
            Decorations = WindowDecorations.ExtendClientArea,
            StartupLocation = WindowStartupLocation.CenterScreen,
            Backdrop = WindowBackdrop.None,
        }) { Content = view };

        var decided = false;
        CancellationTokenRegistration registration = default;
        void Finish(bool result)
        {
            if (decided) return;
            decided = true;
            completion.TrySetResult(result);
        }

        view.Decision = Finish;
        window.Closed += _ =>
        {
            Finish(false);
            if (registration != default) registration.Dispose();
        };
        if (cancellationToken.CanBeCanceled)
        {
            registration = cancellationToken.Register(() => dispatcher.Post(() =>
            {
                if (!window.IsClosed)
                {
                    Finish(false);
                    window.Close();
                }
            }));
        }
        window.Show();
        window.Activate();
    }
}

/// <summary>
/// 为动作处理器增加执行前确认。只有用户明确确认后才调用内部处理器；取消、关闭或确认框异常时不会执行。
/// Adds a pre-execution confirmation to an action handler. The inner handler runs only after explicit confirmation.
/// </summary>
internal sealed class ConfirmationRequiredHandler : ICommandHandler, IActionCommandHandler
{
    private readonly IPluginContext _context;
    private readonly string _commandId;
    private readonly IActionCommandHandler _inner;
    private readonly Func<ConfirmationPrompt> _createPrompt;
    private readonly IConfirmationService _confirmation;

    public ConfirmationRequiredHandler(
        IPluginContext context,
        string commandId,
        IActionCommandHandler inner,
        Func<ConfirmationPrompt> createPrompt,
        IConfirmationService confirmation)
    {
        _context = context;
        _commandId = commandId;
        _inner = inner;
        _createPrompt = createPrompt;
        _confirmation = confirmation;
    }

    /// <summary>通过全局快捷键触发时保留启动器，确保确认框有可见的所属窗口。</summary>
    public bool PreserveLauncherOnHotkey => true;

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input) =>
        ExecuteAfterConfirmationAsync(context, () => _inner.ExecuteAsync(context, input));

    public Task<CommandAction> ExecuteHotkeyAsync(CommandContext context, LauncherInput input) =>
        ExecuteAfterConfirmationAsync(context, () => _inner.ExecuteHotkeyAsync(context, input));

    private async Task<CommandAction> ExecuteAfterConfirmationAsync(
        CommandContext context,
        Func<Task<CommandAction>> executeInner)
    {
        bool confirmed;
        try
        {
            confirmed = await _confirmation
                .ConfirmAsync(_createPrompt(), context.CancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _context.Log.Info($"确认已取消，未执行高危操作：{_commandId}。");
            return new CommandAction.KeepOpen(null);
        }
        catch (Exception ex)
        {
            // 确认界面不可用时按拒绝处理，绝不能跳过确认直接执行高危动作。
            // Fail closed when the confirmation UI is unavailable; never execute a high-risk action unconfirmed.
            _context.Log.Error($"显示高危操作确认框失败，已取消 {_commandId}。", ex);
            return new CommandAction.KeepOpen(Strings.systemtools_confirm_dialog_failed.CurrentValue);
        }

        if (!confirmed)
        {
            _context.Log.Info($"用户取消高危操作：{_commandId}。");
            return new CommandAction.KeepOpen(null);
        }

        _context.Log.Info($"用户确认高危操作：{_commandId}。");
        return await executeInner().ConfigureAwait(false);
    }
}

/// <summary>需要执行前确认的高危动作及其中英文文案。</summary>
internal static class DangerousActionPrompts
{
    public static IReadOnlyList<string> CommandIds { get; } =
    [
        "sleep",
        "shutdown",
        "restart",
        "empty-recycle",
        "restart-explorer",
    ];

    public static ConfirmationPrompt Create(string commandId) => commandId switch
    {
        "sleep" => new ConfirmationPrompt(
            Strings.systemtools_confirm_sleep_title.CurrentValue,
            Strings.systemtools_confirm_sleep_message.CurrentValue,
            Strings.systemtools_confirm_sleep_action.CurrentValue,
            Strings.systemtools_confirm_cancel.CurrentValue),
        "shutdown" => new ConfirmationPrompt(
            Strings.systemtools_confirm_shutdown_title.CurrentValue,
            Strings.systemtools_confirm_shutdown_message.CurrentValue,
            Strings.systemtools_confirm_shutdown_action.CurrentValue,
            Strings.systemtools_confirm_cancel.CurrentValue),
        "restart" => new ConfirmationPrompt(
            Strings.systemtools_confirm_restart_title.CurrentValue,
            Strings.systemtools_confirm_restart_message.CurrentValue,
            Strings.systemtools_confirm_restart_action.CurrentValue,
            Strings.systemtools_confirm_cancel.CurrentValue),
        "empty-recycle" => new ConfirmationPrompt(
            Strings.systemtools_confirm_empty_recycle_title.CurrentValue,
            Strings.systemtools_confirm_empty_recycle_message.CurrentValue,
            Strings.systemtools_confirm_empty_recycle_action.CurrentValue,
            Strings.systemtools_confirm_cancel.CurrentValue),
        "restart-explorer" => new ConfirmationPrompt(
            Strings.systemtools_confirm_restart_explorer_title.CurrentValue,
            Strings.systemtools_confirm_restart_explorer_message.CurrentValue,
            Strings.systemtools_confirm_restart_explorer_action.CurrentValue,
            Strings.systemtools_confirm_cancel.CurrentValue),
        _ => throw new ArgumentOutOfRangeException(nameof(commandId), commandId, "该命令不需要确认。"),
    };
}
