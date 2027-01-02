using System.Globalization;
using XTools.Contracts;
using Timestamp.Localization;

namespace Timestamp;

/// <summary>
/// 时间戳工具插件入口。
/// The entry point of the timestamp tool plugin.
/// </summary>
public sealed class TimestampPlugin : IPlugin
{
    private IPluginContext? _context;

    /// <inheritdoc />
    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _context = context;
        context.Log.Info("时间戳工具已初始化。");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers() =>
        new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["convert"] = new ConvertHandler(),
            ["now"] = new NowHandler(),
        };

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// “时间戳转换”结果命令：把输入解析成本地时间、UTC 时间与 Unix 时间戳。
/// The "timestamp convert" result command: parses the input into local time, UTC time, and Unix timestamps.
/// </summary>
internal sealed class ConvertHandler : IResultsCommandHandler, IInputMatcher
{
    private static readonly string[] CommandPrefixes =
    [
        "timestamp", "convert time", "date time", "时间戳转换", "时间转换", "日期转换",
        "time", "unix", "时间戳", "日期",
    ];

    internal static string NormalizeInput(string? raw)
    {
        var text = raw?.Trim() ?? string.Empty;
        foreach (var prefix in CommandPrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (text.Length == prefix.Length || char.IsWhiteSpace(text[prefix.Length])))
            {
                return text[prefix.Length..].Trim();
            }
        }

        return text;
    }

    public bool CanMatch(LauncherInput input)
    {
        var text = NormalizeInput(input.Text);
        if (text.Length is 10 or 13 && !text.AsSpan().ContainsAnyExceptInRange('0', '9'))
            return true;

        // 限定日期的结构，避免 TryParse 把短数字、算式和孤立时间当成日期。
        return text.Length is >= 8 and <= 128
            && text[4] is '-' or '/' && text.AsSpan(5, 3).Contains(text[4])
            && !text.AsSpan(0, 4).ContainsAnyExceptInRange('0', '9')
            && TimestampParser.TryParseDate(text, out _);
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var text = NormalizeInput(input.Text);
        if (!TimestampParser.TryParse(text, out var instant, out var error))
        {
            return Task.FromResult<IReadOnlyList<CommandResultItem>>(
            [
                new CommandResultItem
                {
                    Id = "hint",
                    Title = text.Length == 0
                        ? Strings.timestamp_input_hint.CurrentValue
                        : Strings.timestamp_timestamp_plugin_010.CurrentValue,
                    Subtitle = error,
                    Icon = IconSpec.FromEmoji(text.Length == 0 ? "🕒" : "⚠"),
                },
            ]);
        }

        var offset = instant.ToLocalTime().ToString("zzz", CultureInfo.InvariantCulture);

        return Task.FromResult<IReadOnlyList<CommandResultItem>>(
        [
            new CommandResultItem
            {
                Id = "local",
                Title = TimestampParser.FormatLocal(instant),
                Subtitle = string.Format(Strings.timestamp_timestamp_plugin_009.CurrentValue, offset),
                Icon = IconSpec.FromEmoji("🕒"),
            },
            new CommandResultItem
            {
                Id = "utc",
                Title = TimestampParser.FormatUtc(instant),
                Subtitle = Strings.timestamp_timestamp_plugin_008.CurrentValue,
                Icon = IconSpec.FromEmoji("🌐"),
            },
            new CommandResultItem
            {
                Id = "seconds",
                Title = TimestampParser.ToSeconds(instant),
                Subtitle = Strings.timestamp_timestamp_plugin_007.CurrentValue,
                Icon = IconSpec.FromEmoji("🔢"),
            },
            new CommandResultItem
            {
                Id = "millis",
                Title = TimestampParser.ToMilliseconds(instant),
                Subtitle = Strings.timestamp_timestamp_plugin_006.CurrentValue,
                Icon = IconSpec.FromEmoji("🔢"),
            },
        ]);
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var text = NormalizeInput(input.Text);
        if (!TimestampParser.TryParse(text, out var instant, out var error))
        {
            return Task.FromResult<CommandAction>(new CommandAction.KeepOpen(error));
        }

        CommandAction? action = itemId switch
        {
            "local" => new CommandAction.CopyText(TimestampParser.FormatLocal(instant)),
            "utc" => new CommandAction.CopyText(TimestampParser.FormatUtc(instant)),
            "seconds" => new CommandAction.CopyText(TimestampParser.ToSeconds(instant)),
            "millis" => new CommandAction.CopyText(TimestampParser.ToMilliseconds(instant)),
            _ => null,
        };

        return Task.FromResult(action ?? new CommandAction.KeepOpen(null));
    }
}

/// <summary>
/// “当前时间戳”结果命令：复制当前 Unix 时间戳。
/// The "current timestamp" result command: copies the current Unix timestamp.
/// </summary>
internal sealed class NowHandler : ICommandHandler, IResultsCommandHandler
{
    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.Now;

        return Task.FromResult<IReadOnlyList<CommandResultItem>>(
        [
            new CommandResultItem
            {
                Id = "seconds",
                Title = TimestampParser.ToSeconds(now),
                Subtitle = string.Format(Strings.timestamp_timestamp_plugin_005.CurrentValue, now),
                Icon = IconSpec.FromEmoji("🕒"),
            },
            new CommandResultItem
            {
                Id = "millis",
                Title = TimestampParser.ToMilliseconds(now),
                Subtitle = Strings.timestamp_timestamp_plugin_004.CurrentValue,
                Icon = IconSpec.FromEmoji("🔢"),
            },
        ]);
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var text = itemId == "millis"
            ? TimestampParser.ToMilliseconds(now)
            : TimestampParser.ToSeconds(now);
        context.Plugin.Log.Info($"复制当前时间戳 {text}。");
        return Task.FromResult<CommandAction>(new CommandAction.CopyText(text));
    }
}

/// <summary>
/// 时间戳与日期时间之间的解析与格式化。
/// Parsing and formatting between timestamps and date-time values.
/// </summary>
internal static class TimestampParser
{
    /// <summary>
    /// 尝试把文本解析为时间点：10/13 位 Unix 时间戳，或可识别的日期时间。
    /// Tries to parse text into a point in time: a 10- or 13-digit Unix timestamp, or a recognizable date-time.
    /// </summary>
    /// <param name="text">
    /// 已去除首尾空白的输入文本。
    /// The input text with leading and trailing whitespace removed.
    /// </param>
    /// <param name="instant">
    /// 解析结果；失败时为 <see langword="default"/>。
    /// The parsed result; <see langword="default"/> on failure.
    /// </param>
    /// <param name="error">
    /// 失败原因；成功时为空字符串。
    /// The failure reason; an empty string on success.
    /// </param>
    /// <returns>
    /// 解析成功时为 <see langword="true"/>。
    /// <see langword="true"/> when parsing succeeds.
    /// </returns>
    public static bool TryParse(string text, out DateTimeOffset instant, out string error)
    {
        instant = default;

        if (text.Length == 0)
        {
            error = Strings.timestamp_timestamp_plugin_002.CurrentValue;
            return false;
        }

        if (
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && (text.Length == 10 || text.Length == 13)
        )
        {
            try
            {
                instant =
                    text.Length == 10
                        ? DateTimeOffset.FromUnixTimeSeconds(number)
                        : DateTimeOffset.FromUnixTimeMilliseconds(number);
                error = string.Empty;
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                error = Strings.timestamp_timestamp_plugin_001.CurrentValue;
                return false;
            }
        }

        var valid = TryParseDate(text, out instant);
        error = valid ? string.Empty : Strings.timestamp_timestamp_plugin_003.CurrentValue;
        return valid;
    }

    // 内容匹配不加载本地化错误消息。
    internal static bool TryParseDate(string text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out instant)
        || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out instant);

    /// <summary>
    /// 本地时间，保留非零毫秒。
    /// Local time, retaining nonzero milliseconds.
    /// </summary>
    public static string FormatLocal(DateTimeOffset instant) =>
        instant.ToLocalTime().ToString(DateFormat(instant), CultureInfo.CurrentCulture);

    /// <summary>
    /// UTC 时间，保留非零毫秒。
    /// UTC time, retaining nonzero milliseconds.
    /// </summary>
    public static string FormatUtc(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString(DateFormat(instant), CultureInfo.InvariantCulture);

    private static string DateFormat(DateTimeOffset instant) =>
        instant.Millisecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.fff";

    /// <summary>
/// Unix 秒级时间戳文本。
/// Unix timestamp text in seconds.
/// </summary>
    public static string ToSeconds(DateTimeOffset instant) =>
        instant.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    /// <summary>
/// Unix 毫秒级时间戳文本。
/// Unix timestamp text in milliseconds.
/// </summary>
    public static string ToMilliseconds(DateTimeOffset instant) =>
        instant.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
}
