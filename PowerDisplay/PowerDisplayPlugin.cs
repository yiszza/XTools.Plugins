using System.Globalization;
using System.Text.RegularExpressions;
using XTools.Contracts;
using PowerDisplay.Services;
using PowerDisplay.Views;
using PowerDisplay.Localization;

namespace PowerDisplay;

/// <summary>
/// PowerDisplay 插件入口：通过 Dxva2 调节外接显示器的亮度（优先高层亮度接口，VCP 0x10 回退）。
/// Entry point of the PowerDisplay plugin: adjusts external display brightness through Dxva2
/// (high-level brightness API first, VCP 0x10 as the fallback).
/// </summary>
public sealed class PowerDisplayPlugin : IPlugin
{
    private DisplayController? _controller;

    /// <inheritdoc />
    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        var controller = new DisplayController(context);
        _controller = controller;
        // 事件监听与后台预热都不阻塞初始化；加载耗时保持在宿主的 5 秒预算内。
        // Neither the event watcher nor the warm-up blocks initialization, keeping load well inside the host's 5 s budget.
        controller.StartEventWatcher();
        controller.StartWarmUp();
        context.Log.Info("PowerDisplay 插件已初始化，正在后台检测显示器。");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        var controller = _controller ?? throw new InvalidOperationException(Strings.plugin_not_initialized.CurrentValue);
        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["panel"] = new PanelHandler(controller),
            ["brightness-up"] = new BrightnessStepHandler(controller, 1),
            ["brightness-down"] = new BrightnessStepHandler(controller, -1),
            ["quick"] = new QuickSetHandler(controller),
        };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var controller = Interlocked.Exchange(ref _controller, null);
        if (controller is not null)
        {
            await controller.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>“显示器亮度”界面命令：挂载亮度面板。</summary>
internal sealed class PanelHandler : ICommandHandler, IUiCommandHandler
{
    private readonly DisplayController _controller;

    public PanelHandler(DisplayController controller)
    {
        _controller = controller;
    }

    public ILayout? CreateLayout(ILayoutContext context, LauncherInput input) => new DisplayPanelView(context, _controller);
}

/// <summary>“调亮屏幕 / 调暗屏幕”动作命令：把所有可调节亮度的显示器调整一档。</summary>
internal sealed class BrightnessStepHandler : ICommandHandler, IActionCommandHandler
{
    private readonly DisplayController _controller;
    private readonly int _direction;

    public BrightnessStepHandler(DisplayController controller, int direction)
    {
        _controller = controller;
        _direction = direction;
    }

    public async Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input)
    {
        try
        {
            var step = _controller.StepPercent * _direction;
            var message = await _controller.AdjustBrightnessAsync(step, context.CancellationToken).ConfigureAwait(false);
            return new CommandAction.KeepOpen(message);
        }
        catch (OperationCanceledException)
        {
            return new CommandAction.KeepOpen(null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            context.Plugin.Log.Error("调节亮度失败。", ex);
            return new CommandAction.KeepOpen(string.Format(Strings.adjust_failed.CurrentValue, ex.Message));
        }
    }
}

/// <summary>
/// “亮度快捷设置”结果命令：解析「亮度 70」「brightness 70」「把亮度调到 60%」之类的输入，列出可设置的显示器；
/// 只输入「亮度」时列出当前亮度。
/// The quick brightness results command: parses inputs like "亮度 70", "brightness 70" or "把亮度调到 60%" and
/// lists the displays to apply them to; a bare "亮度" lists current brightness.
/// </summary>
internal sealed class QuickSetHandler : IResultsCommandHandler, IInputMatcher
{
    public bool CanMatch(LauncherInput input)
    {
        if (input.Text.Length is 0 or > 128
            || (!input.Text.Contains("亮度", StringComparison.Ordinal)
                && !input.Text.Contains("brightness", StringComparison.OrdinalIgnoreCase)))
            return false;

        var match = QueryPattern.Match(input.Text);
        var value = match.Groups["value"];
        return match.Success && (!value.Success ||
            (int.TryParse(value.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var percent)
                && percent <= 100));
    }

    private static readonly Regex QueryPattern = new(
        @"^\s*(?:(?:(?:set|adjust)\s+)?brightness(?:\s+level)?|setbrightness|(?:(?:设置|设定|调节|调整|调|把)\s*)?亮度值?)\s*(?:(?:调到|调为|设为|设置为|设置成|设成|到|为|=|:|：)\s*)?(?<value>\d{1,3})?\s*(?:%|％)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly DisplayController _controller;

    public QuickSetHandler(DisplayController controller)
    {
        _controller = controller;
    }

    public async Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        var text = input.Text;
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<CommandResultItem>();
        }

        var match = QueryPattern.Match(text);
        if (!match.Success)
        {
            return Array.Empty<CommandResultItem>();
        }

        // 结果命令查询超时只有 2 秒：这里只等已有检测结果，超时先返回空，检测仍在后台继续。
        // The host gives results queries only 2 s: wait for an in-flight discovery briefly and return empty on timeout.
        try
        {
            await _controller
                .EnsureDiscoveredAsync(context.CancellationToken)
                .WaitAsync(TimeSpan.FromMilliseconds(1400), context.CancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Array.Empty<CommandResultItem>();
        }

        var monitors = _controller.Monitors;
        if (monitors.Count == 0)
        {
            return Array.Empty<CommandResultItem>();
        }

        var label = Strings.brightness_label.CurrentValue;
        var items = new List<CommandResultItem>();

        if (match.Groups["value"].Success
            && int.TryParse(match.Groups["value"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent))
        {
            if (percent is < 0 or > 100)
            {
                return items;
            }

            if (monitors.Count > 1)
            {
                items.Add(new CommandResultItem
                {
                    Id = "all",
                    Title = string.Format(Strings.all_displays_title.CurrentValue, label, percent),
                    Subtitle = Strings.apply_all_subtitle.CurrentValue,
                    Icon = BrightnessIcon(),
                    Score = 1.0,
                });
            }

            foreach (var monitor in monitors)
            {
                items.Add(new CommandResultItem
                {
                    Id = "monitor:" + monitor.Id,
                    Title = string.Format(Strings.monitor_title.CurrentValue, monitor.Name, label, percent),
                    Subtitle = Strings.apply_subtitle.CurrentValue,
                    Icon = BrightnessIcon(),
                    Score = 0.9,
                });
            }

            return items;
        }

        // 没带数值：显示当前亮度，并提示怎样直接设置。
        // No value: show current brightness and hint how to set it directly.
        foreach (var monitor in monitors)
        {
            items.Add(new CommandResultItem
            {
                Id = "info:" + monitor.Id,
                Title = string.Format(Strings.current_title.CurrentValue, monitor.Name, label, monitor.Percent),
                Subtitle = Strings.current_subtitle.CurrentValue,
                Icon = BrightnessIcon(),
            });
        }

        return items;
    }

    public async Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        if (itemId.StartsWith("info:", StringComparison.Ordinal))
        {
            return new CommandAction.KeepOpen(null);
        }

        var match = QueryPattern.Match(input.Text);
        if (!match.Success
            || !match.Groups["value"].Success
            || !int.TryParse(match.Groups["value"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent)
            || percent is < 0 or > 100)
        {
            return new CommandAction.KeepOpen(null);
        }

        var current = _controller.Monitors;
        if (itemId.StartsWith("monitor:", StringComparison.Ordinal))
        {
            var monitorId = itemId["monitor:".Length..];
            current = current.Where(monitor => monitor.Id == monitorId).ToList();
        }
        else if (itemId != "all")
        {
            return new CommandAction.KeepOpen(null);
        }

        if (current.Count == 0)
        {
            return new CommandAction.KeepOpen(Strings.display_gone.CurrentValue);
        }

        try
        {
            var results = await Task.WhenAll(
                current.Select(monitor => _controller.ApplyAsync(monitor, percent, context.CancellationToken))).ConfigureAwait(false);
            var failed = results.Where(result => !result.Success).ToList();
            var label = Strings.brightness_label.CurrentValue;

            string toast;
            if (current.Count == 1)
            {
                toast = results[0].Success
                    ? string.Format(Strings.set_single_ok.CurrentValue, label, percent)
                    : string.Format(Strings.set_single_failed.CurrentValue, results[0].Error);
            }
            else if (failed.Count == 0)
            {
                toast = string.Format(Strings.set_all_ok.CurrentValue, label, percent, current.Count);
            }
            else
            {
                toast = string.Format(Strings.set_some_failed.CurrentValue, failed.Count, failed[0].Error);
            }

            return new CommandAction.KeepOpen(toast);
        }
        catch (OperationCanceledException)
        {
            return new CommandAction.KeepOpen(null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            context.Plugin.Log.Error("设置亮度失败。", ex);
            return new CommandAction.KeepOpen(string.Format(Strings.set_single_failed.CurrentValue, ex.Message));
        }
    }

    private static IconSpec BrightnessIcon() => IconSpec.FromEmoji("🔆");
}
