using System.Globalization;
using SystemTools.Localization;

namespace SystemTools;

/// <summary>
/// 容量、开机时长与百分比的纯格式化函数，便于单独验证边界值。
/// Pure formatting helpers for sizes, uptime, and percentages, kept separate so edge cases can be tested.
/// </summary>
public static class SystemInfoFormat
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>
    /// 把字节数格式化为带单位的容量，按 1024 进制，与 Windows 资源管理器口径一致。
    /// Formats a byte count as a unit-suffixed size using 1024-based units, matching Windows Explorer.
    /// </summary>
    /// <param name="bytes">
    /// 字节数。
    /// The byte count.
    /// </param>
    /// <returns>
    /// 形如 <c>123.4 GB</c> 的文本。
    /// Text such as <c>123.4 GB</c>.
    /// </returns>
    public static string Bytes(ulong bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        // 字节本身不留小数，KB 以上保留一位并按需省略 0，兼顾可读与精度。
        // No decimals for bytes; one decimal from KB up with trailing zeros dropped, balancing readability and precision.
        var format = unit == 0 ? "0" : "0.#";
        var text = value.ToString(format, CultureInfo.CurrentCulture);

        // 向上取整后可能出现 1024.0，需要进位到下一个单位。
        // Rounding can produce 1024.0, which must carry into the next unit.
        if (text == "1024" && unit < Units.Length - 1)
        {
            unit++;
            text = (1.0).ToString("0.#", CultureInfo.CurrentCulture);
        }

        return $"{text} {Units[unit]}";
    }

    /// <summary>
    /// 把已用空间与总空间换算成百分比（0–100 的整数）。
    /// Converts used and total space into a percentage (an integer from 0 to 100).
    /// </summary>
    /// <param name="used">
    /// 已用字节数。
    /// The used byte count.
    /// </param>
    /// <param name="total">
    /// 总字节数；为 0 时返回 0。
    /// The total byte count; returns 0 when it is 0.
    /// </param>
    /// <returns>
    /// 百分比。
    /// The percentage.
    /// </returns>
    public static int Percent(ulong used, ulong total) =>
        total == 0 ? 0 : (int)Math.Clamp(Math.Round(used * 100.0 / total), 0, 100);

    /// <summary>
    /// 把 Windows 内部版本号映射为可读的系统名称。
    /// <c>RuntimeInformation.OSDescription</c> 在 Windows 11 上也报告 10.0，只有版本号能区分。
    /// Maps a Windows build number to a readable OS name. <c>RuntimeInformation.OSDescription</c> reports 10.0 on
    /// Windows 11 as well, so only the build number distinguishes them.
    /// </summary>
    /// <param name="build">
    /// 内部版本号。
    /// The build number.
    /// </param>
    /// <returns>
    /// 形如 <c>Windows 11 (22631)</c> 的名称。
    /// A name such as <c>Windows 11 (22631)</c>.
    /// </returns>
    public static string WindowsVersion(int build) => build switch
    {
        >= 22000 => $"Windows 11 ({build})",
        >= 10240 => $"Windows 10 ({build})",
        _ => $"Windows ({build})",
    };

    /// <summary>
    /// 把开机时长格式化为“3 天 4 小时”这类文本。
    /// Formats an uptime span as text such as "3d 4h".
    /// </summary>
    /// <param name="uptime">
    /// 开机时长。
    /// The uptime span.
    /// </param>
    /// <returns>
    /// 时长文本；不足一分钟时返回对应提示。
    /// The text, or a hint when the span is under one minute.
    /// </returns>
    public static string Uptime(TimeSpan uptime)
    {
        if (uptime < TimeSpan.FromMinutes(1))
        {
            return Strings.systemtools_uptime_less_minute.CurrentValue;
        }

        if (uptime.Days > 0)
        {
            return string.Format(Strings.systemtools_uptime_days_hours.CurrentValue, uptime.Days, uptime.Hours);
        }

        if (uptime.Hours > 0)
        {
            return string.Format(Strings.systemtools_uptime_hours_minutes.CurrentValue, uptime.Hours, uptime.Minutes);
        }

        return string.Format(Strings.systemtools_uptime_minutes.CurrentValue, uptime.Minutes);
    }
}
