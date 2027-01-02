using Todo.Localization;

namespace Todo.Services;


internal enum DraftKind
{
    Empty,
    Ok,
    Invalid,
    Expired,
}

/// <summary>解析后的草稿：标题与可选提醒。时间字段使用本地时区解析后换算为 UTC。</summary>
internal sealed record DraftResult(
    DraftKind Kind,
    string Title,
    DateTimeOffset? RemindAtUtc,
    int? RelativeMinutes,
    DateTime? LocalRemindDateTime,
    string? Message,
    bool CanKeepPlain);

internal enum ReminderFieldKind
{
    None,
    Ok,
    Invalid,
    Past,
    DstInvalid,
    DstAmbiguous,
}

internal sealed record ReminderFieldResult(
    ReminderFieldKind Kind,
    DateTimeOffset? RemindAtUtc,
    DateTime? LocalDateTime,
    string? Message);

/// <summary>
/// 待办草稿与时间语法解析。只解析末尾由空白隔开、以 @ 开头的时间段；支持：
/// @HH:mm（下一次，今天已到或已过则明天）、@今天 HH:mm、@明天 HH:mm、@+Nm（1–10080 分钟）、
/// @YYYY-MM-DD HH:mm。半角符号、24 小时制；正文中的邮箱不会被拆分。
/// </summary>
internal static class DraftParser
{
    public const int MinRelativeMinutes = 1;
    public const int MaxRelativeMinutes = 10080;

    private static readonly string[] Keywords =
    [
        "reminders", "待办事项", "reminder", "tasks", "todo", "task",
        "待办", "提醒", "任务", "清单",
    ];

    private static int LauncherPrefixLength(string text)
    {
        foreach (var keyword in Keywords)
        {
            if (text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
                && (text.Length == keyword.Length || char.IsWhiteSpace(text[keyword.Length])))
                return keyword.Length;
        }
        return 0;
    }

    public static bool HasLauncherPrefix(string text) => LauncherPrefixLength(text) != 0;

    /// <summary>提取启动器输入中关键词之后的部分；关键词须后接空白或位于末尾。</summary>
    public static bool TryExtractLauncherArgument(string? inputText, out string argument)
    {
        var text = inputText?.Trim() ?? string.Empty;
        var length = LauncherPrefixLength(text);
        argument = length == 0 ? string.Empty : text[length..].TrimStart();
        return length != 0;
    }

    public static DraftResult ParseDraft(string? rawDraft, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var text = rawDraft?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return new DraftResult(DraftKind.Empty, string.Empty, null, null, null, null, false);
        }

        var nowLocalOffset = timeProvider.GetLocalNow();
        var nowLocal = DateTime.SpecifyKind(nowLocalOffset.DateTime, DateTimeKind.Unspecified);
        var timeZone = timeProvider.LocalTimeZone;

        // 找出末尾由空白隔开的时间段（一个或两个 token，以 @ 开头）。
        string titlePart;
        string? spec = null;
        var lastWhitespace = LastWhitespaceIndex(text);
        if (lastWhitespace < 0)
        {
            if (text.StartsWith('@'))
            {
                titlePart = string.Empty;
                spec = text[1..];
            }
            else
            {
                titlePart = text;
            }
        }
        else
        {
            var lastStart = lastWhitespace + 1;
            var lastToken = text[lastStart..];
            var beforeLast = text[..lastWhitespace].TrimEnd();
            if (lastToken.StartsWith('@'))
            {
                titlePart = text[..lastStart].Trim();
                spec = lastToken[1..];
            }
            else
            {
                var prevWhitespace = LastWhitespaceIndex(beforeLast);
                var prevStart = prevWhitespace + 1;
                var prevToken = prevStart < beforeLast.Length ? beforeLast[prevStart..] : string.Empty;
                if (prevToken.StartsWith('@'))
                {
                    titlePart = text[..prevStart].Trim();
                    spec = (prevToken[1..] + " " + lastToken).Trim();
                }
                else
                {
                    titlePart = text;
                }
            }
        }

        if (spec is null)
        {
            // 普通文本，没有提醒。
            if (titlePart.Length == 0)
            {
                return new DraftResult(DraftKind.Empty, string.Empty, null, null, null, null, false);
            }

            if (titlePart.Length > TodoStore.MaxTitleLength)
            {
                return new DraftResult(
                    DraftKind.Invalid,
                    titlePart,
                    null,
                    null,
                    null,
                    string.Format(Strings.title_too_long.CurrentValue, TodoStore.MaxTitleLength),
                    false);
            }

            return new DraftResult(DraftKind.Ok, titlePart, null, null, null, null, false);
        }

        if (titlePart.Length == 0)
        {
            return new DraftResult(DraftKind.Invalid, string.Empty, null, null, null, Strings.title_required.CurrentValue, false);
        }

        if (titlePart.Length > TodoStore.MaxTitleLength)
        {
            return new DraftResult(
                DraftKind.Invalid,
                titlePart,
                null,
                null,
                null,
                string.Format(Strings.title_too_long.CurrentValue, TodoStore.MaxTitleLength),
                false);
        }

        var time = ParseTimeSpec(spec, nowLocal, timeZone);
        return time.Kind switch
        {
            TimeSpecKind.Ok => new DraftResult(
                DraftKind.Ok,
                titlePart,
                time.RemindAtUtc,
                time.RelativeMinutes,
                time.LocalDateTime,
                null,
                false),
            TimeSpecKind.Expired => new DraftResult(
                DraftKind.Expired,
                titlePart,
                null,
                null,
                time.LocalDateTime,
                time.Message,
                false),
            _ => new DraftResult(
                DraftKind.Invalid,
                titlePart,
                null,
                null,
                null,
                time.Message ?? InvalidTimeMessage,
                true),
        };
    }

    /// <summary>
    /// 解析新增/编辑行的日期与时间字段。仅改标题时传入原始的日期时间文本与已有提醒时刻，
    /// 若两个文本都没变则原样保留已有提醒（即使已过期，也不擅自改变计划）。
    /// </summary>
    public static ReminderFieldResult ResolveDateFields(
        string? dateText,
        string? timeText,
        TimeProvider timeProvider,
        string? existingDateText = null,
        string? existingTimeText = null,
        DateTimeOffset? existingRemindAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var dateValue = dateText?.Trim() ?? string.Empty;
        var timeValue = timeText?.Trim() ?? string.Empty;

        if (dateValue.Length == 0 && timeValue.Length == 0)
        {
            return new ReminderFieldResult(ReminderFieldKind.None, null, null, null);
        }

        if (dateValue.Length == 0 || timeValue.Length == 0)
        {
            return new ReminderFieldResult(
                ReminderFieldKind.Invalid,
                null,
                null,
                Strings.draft_fill_both_date_time.CurrentValue);
        }

        if (existingRemindAtUtc is { } existing &&
            string.Equals(dateValue, existingDateText?.Trim(), StringComparison.Ordinal) &&
            string.Equals(timeValue, existingTimeText?.Trim(), StringComparison.Ordinal) &&
            TryParseDate(dateValue, out var existingDate) &&
            TryParseTime(timeValue, out var existingTime))
        {
            var unchangedLocal = DateTime.SpecifyKind(existingDate.Date + existingTime, DateTimeKind.Unspecified);
            return new ReminderFieldResult(ReminderFieldKind.Ok, existing, unchangedLocal, null);
        }

        if (!TryParseDate(dateValue, out var date))
        {
            return new ReminderFieldResult(
                ReminderFieldKind.Invalid,
                null,
                null,
                Strings.draft_date_format_invalid.CurrentValue);
        }

        if (!TryParseTime(timeValue, out var time))
        {
            return new ReminderFieldResult(
                ReminderFieldKind.Invalid,
                null,
                null,
                Strings.draft_time_format_invalid.CurrentValue);
        }

        var local = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Unspecified);
        var timeZone = timeProvider.LocalTimeZone;
        if (timeZone.IsInvalidTime(local))
        {
            return new ReminderFieldResult(
                ReminderFieldKind.DstInvalid,
                null,
                local,
                Strings.draft_dst_nonexistent.CurrentValue);
        }

        if (timeZone.IsAmbiguousTime(local))
        {
            return new ReminderFieldResult(
                ReminderFieldKind.DstAmbiguous,
                null,
                local,
                Strings.draft_dst_ambiguous.CurrentValue);
        }

        var nowLocal = DateTime.SpecifyKind(timeProvider.GetLocalNow().DateTime, DateTimeKind.Unspecified);
        if (local <= nowLocal)
        {
            return new ReminderFieldResult(
                ReminderFieldKind.Past,
                null,
                local,
                Strings.draft_reminder_in_past.CurrentValue);
        }

        var offset = timeZone.GetUtcOffset(local);
        var utc = new DateTimeOffset(local, offset).ToUniversalTime();
        return new ReminderFieldResult(ReminderFieldKind.Ok, utc, local, null);
    }

    public static bool TryParseDate(string text, out DateTime date)
    {
        date = default;
        if (text.Length != 10 || text[4] != '-' || text[7] != '-')
        {
            return false;
        }

        if (!TryParseDigits(text, 0, 4, out var year) ||
            !TryParseDigits(text, 5, 2, out var month) ||
            !TryParseDigits(text, 8, 2, out var day))
        {
            return false;
        }

        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Max(1, year), month))
        {
            return false;
        }

        date = new DateTime(year, month, day);
        return true;
    }

    public static bool TryParseTime(string text, out TimeSpan time)
    {
        time = default;
        var colon = text.IndexOf(':');
        if (colon < 1 || colon > 2 || text.Length != colon + 3)
        {
            return false;
        }

        if (!TryParseDigits(text, 0, colon, out var hour) ||
            !TryParseDigits(text, colon + 1, 2, out var minute))
        {
            return false;
        }

        if (hour > 23 || minute > 59)
        {
            return false;
        }

        time = new TimeSpan(hour, minute, 0);
        return true;
    }

    private static string InvalidTimeMessage =>
        Strings.draft_unrecognized_time.CurrentValue;

    private static TimeSpec ParseTimeSpec(string spec, DateTime nowLocal, TimeZoneInfo timeZone)
    {
        spec = spec.Trim();
        if (spec.Length == 0)
        {
            return TimeSpec.Invalid(InvalidTimeMessage);
        }

        if (spec[0] == '+')
        {
            if (!TryParseRelative(spec, out var minutes))
            {
                return TimeSpec.Invalid(Strings.relative_minutes_invalid.CurrentValue);
            }

            var previewLocal = nowLocal.AddMinutes(minutes);
            return TimeSpec.Relative(minutes, previewLocal);
        }

        var parts = spec.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
        {
            var token = parts[0];
            if (TryParseTime(token, out var time))
            {
                var candidate = DateTime.SpecifyKind(nowLocal.Date + time, DateTimeKind.Unspecified);
                if (candidate <= nowLocal)
                {
                    candidate = DateTime.SpecifyKind(candidate.AddDays(1), DateTimeKind.Unspecified);
                }

                return ResolveLocal(candidate, timeZone);
            }

            if (IsDateOnlyToken(token))
            {
                return TimeSpec.Invalid(Strings.draft_missing_time.CurrentValue);
            }

            return TimeSpec.Invalid(InvalidTimeMessage);
        }

        if (parts.Length == 2)
        {
            var dateToken = parts[0];
            var timeToken = parts[1];
            if (!TryParseTime(timeToken, out var time))
            {
                return TimeSpec.Invalid(Strings.draft_time_format_examples.CurrentValue);
            }

            DateTime date;
            var isToday = false;
            if (IsToday(dateToken))
            {
                date = nowLocal.Date;
                isToday = true;
            }
            else if (IsTomorrow(dateToken))
            {
                date = nowLocal.Date.AddDays(1);
            }
            else if (TryParseDate(dateToken, out var explicitDate))
            {
                date = explicitDate;
            }
            else
            {
                return TimeSpec.Invalid(Strings.draft_invalid_date_examples.CurrentValue);
            }

            var local = DateTime.SpecifyKind(date + time, DateTimeKind.Unspecified);
            if (isToday && local <= nowLocal)
            {
                return TimeSpec.Expired(local, Strings.draft_today_passed_move_tomorrow.CurrentValue);
            }

            if (local <= nowLocal)
            {
                return TimeSpec.Expired(local, Strings.draft_reminder_in_past.CurrentValue);
            }

            return ResolveLocal(local, timeZone);
        }

        return TimeSpec.Invalid(InvalidTimeMessage);
    }

    private static TimeSpec ResolveLocal(DateTime local, TimeZoneInfo timeZone)
    {
        if (timeZone.IsInvalidTime(local))
        {
            return TimeSpec.Invalid(Strings.draft_dst_nonexistent.CurrentValue);
        }

        if (timeZone.IsAmbiguousTime(local))
        {
            return TimeSpec.Invalid(Strings.draft_dst_ambiguous.CurrentValue);
        }

        var offset = timeZone.GetUtcOffset(local);
        var utc = new DateTimeOffset(local, offset).ToUniversalTime();
        return TimeSpec.Absolute(utc, local);
    }

    private static bool TryParseRelative(string spec, out int minutes)
    {
        minutes = 0;
        if (spec.Length < 3 || spec[0] != '+')
        {
            return false;
        }

        var last = spec[^1];
        if (last != 'm' && last != 'M')
        {
            return false;
        }

        var digitCount = spec.Length - 2;
        if (digitCount < 1 || digitCount > 5)
        {
            return false;
        }

        if (!TryParseDigits(spec, 1, digitCount, out var value))
        {
            return false;
        }

        if (value < MinRelativeMinutes || value > MaxRelativeMinutes)
        {
            return false;
        }

        minutes = value;
        return true;
    }

    private static bool IsToday(string token) => token == "今天" || token.Equals("today", StringComparison.OrdinalIgnoreCase);
    private static bool IsTomorrow(string token) => token == "明天" || token.Equals("tomorrow", StringComparison.OrdinalIgnoreCase);

    private static bool IsDateOnlyToken(string token) =>
        IsToday(token) || IsTomorrow(token) ||
        (token.Length == 10 && token[4] == '-' && token[7] == '-');

    private static bool TryParseDigits(string text, int start, int length, out int value)
    {
        value = 0;
        if (length <= 0 || start < 0 || start + length > text.Length)
        {
            return false;
        }

        for (var i = start; i < start + length; i++)
        {
            var c = text[i];
            if (c < '0' || c > '9')
            {
                return false;
            }

            value = (value * 10) + (c - '0');
        }

        return true;
    }

    private static int LastWhitespaceIndex(string text)
    {
        for (var i = text.Length - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private enum TimeSpecKind
    {
        Ok,
        Expired,
        Invalid,
    }

    private sealed record TimeSpec(
        TimeSpecKind Kind,
        DateTimeOffset? RemindAtUtc,
        int? RelativeMinutes,
        DateTime? LocalDateTime,
        string? Message)
    {
        public static TimeSpec Absolute(DateTimeOffset utc, DateTime local) =>
            new(TimeSpecKind.Ok, utc, null, local, null);

        public static TimeSpec Relative(int minutes, DateTime previewLocal) =>
            new(TimeSpecKind.Ok, null, minutes, previewLocal, null);

        public static TimeSpec Expired(DateTime local, string message) =>
            new(TimeSpecKind.Expired, null, null, local, message);

        public static TimeSpec Invalid(string message) =>
            new(TimeSpecKind.Invalid, null, null, null, message);
    }
}
