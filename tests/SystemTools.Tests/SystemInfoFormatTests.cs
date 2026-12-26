using System.Globalization;
using Echoes;
using SystemTools;
using Xunit;

namespace SystemTools.Tests;

/// <summary>容量、百分比、开机时长与系统版本名称的格式化边界。</summary>
public sealed class SystemInfoFormatTests
{
    [Theory]
    [InlineData(0UL, "0 B")]
    [InlineData(1023UL, "1023 B")]
    [InlineData(1024UL, "1 KB")]
    [InlineData(1536UL, "1.5 KB")]
    [InlineData(1048576UL, "1 MB")]
    [InlineData(1572864UL, "1.5 MB")]
    [InlineData(536870912000UL, "500 GB")]
    [InlineData(1099511627776UL, "1 TB")]
    public void 容量按一千零二十四进制格式化(ulong bytes, string expected)
    {
        Assert.Equal(expected, SystemInfoFormat.Bytes(bytes));
    }

    [Theory]
    [InlineData(0UL, 0UL, 0)]
    [InlineData(50UL, 100UL, 50)]
    [InlineData(1UL, 3UL, 33)]
    [InlineData(100UL, 100UL, 100)]
    [InlineData(200UL, 100UL, 100)]
    public void 使用率百分比被限制在零到一百(ulong used, ulong total, int expected)
    {
        Assert.Equal(expected, SystemInfoFormat.Percent(used, total));
    }

    [Fact]
    public void 分钟以内的开机时长使用提示语()
    {
        var span = TimeSpan.FromSeconds(45);

        WithCulture("zh-CN", () => Assert.Equal("不到 1 分钟", SystemInfoFormat.Uptime(span)));
        WithCulture("en-US", () => Assert.Equal("less than a minute", SystemInfoFormat.Uptime(span)));
    }

    [Fact]
    public void 开机时长按天小时分钟选择精度()
    {
        WithCulture("zh-CN", () =>
        {
            Assert.Equal("12 分钟", SystemInfoFormat.Uptime(TimeSpan.FromMinutes(12)));
            var hours = TimeSpan.FromHours(4) + TimeSpan.FromMinutes(12);
            Assert.Equal("4 小时 12 分钟", SystemInfoFormat.Uptime(hours));
            var days = new TimeSpan(3, 4, 30, 0);
            Assert.Equal("3 天 4 小时", SystemInfoFormat.Uptime(days));
        });

        WithCulture("en-US", () =>
        {
            Assert.Equal("12m", SystemInfoFormat.Uptime(TimeSpan.FromMinutes(12)));
            var hours = TimeSpan.FromHours(4) + TimeSpan.FromMinutes(12);
            Assert.Equal("4h 12m", SystemInfoFormat.Uptime(hours));
            var days = new TimeSpan(3, 4, 30, 0);
            Assert.Equal("3d 4h", SystemInfoFormat.Uptime(days));
        });
    }

    [Theory]
    [InlineData(7601, "Windows (7601)")]
    [InlineData(19045, "Windows 10 (19045)")]
    [InlineData(22000, "Windows 11 (22000)")]
    [InlineData(22631, "Windows 11 (22631)")]
    public void 系统版本按内部版本号区分十和十一(int build, string expected)
    {
        Assert.Equal(expected, SystemInfoFormat.WindowsVersion(build));
    }

    private static void WithCulture(string cultureName, Action action)
    {
        var originalCulture = CultureInfo.CurrentUICulture;
        var originalEchoesCulture = TranslationProvider.Culture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            TranslationProvider.SetCulture(culture);
            action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
            TranslationProvider.SetCulture(originalEchoesCulture);
        }
    }
}
