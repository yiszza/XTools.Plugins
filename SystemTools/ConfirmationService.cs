using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using SystemTools.Localization;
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
/// 使用 FluentAvalonia 原生 ContentDialog 显示确认框。弹窗串行显示，取消、关闭或 Esc 都视为拒绝。
/// Shows confirmations with FluentAvalonia's native ContentDialog. Dialogs are serialized; cancelling, closing, or Esc rejects.
/// </summary>
internal sealed class AvaloniaConfirmationService : IConfirmationService
{
    private const double MinimumOwnerHeight = 300;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<bool> ConfirmAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Dispatcher.UIThread
                .InvokeAsync(() => ShowDialogAsync(prompt, cancellationToken))
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<bool> ShowDialogAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
            ?? throw new InvalidOperationException("系统工具确认框缺少宿主窗口。");
        var originalHeight = owner.Height;
        var resizedOwner = false;

        // 全局快捷键触发时启动器可能仍处于隐藏状态；先恢复窗口，ContentDialog 才有可见的宿主。
        // A global hotkey can fire while the launcher is hidden; restore it so ContentDialog has a visible host.
        if (!owner.IsVisible)
        {
            owner.Show();
        }

        // 启动器搜索结果态最低只有 176 DIP，原生 ContentDialog 会被裁切；临时留出完整高度，关闭后恢复。
        // The search state can be as short as 176 DIP, which clips the native dialog; expand temporarily and restore.
        if (owner.Height < MinimumOwnerHeight)
        {
            owner.Height = MinimumOwnerHeight;
            resizedOwner = true;
        }

        owner.Activate();

        var dialog = CreateDialog(prompt);
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(dialog.Hide));
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            var result = await dialog.ShowAsync(owner);
            return result == FAContentDialogResult.Primary;
        }
        finally
        {
            if (resizedOwner)
            {
                owner.Height = originalHeight;
            }
        }
    }

    private static FAContentDialog CreateDialog(ConfirmationPrompt prompt) => new()
    {
        Title = prompt.Title,
        Content = new TextBlock
        {
            Text = prompt.Message,
            TextWrapping = TextWrapping.Wrap,
        },
        PrimaryButtonText = prompt.ConfirmText,
        CloseButtonText = prompt.CancelText,
        DefaultButton = FAContentDialogButton.Primary,
        IsPrimaryButtonEnabled = true,
    };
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
