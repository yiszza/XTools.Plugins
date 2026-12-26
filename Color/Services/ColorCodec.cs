using System.Globalization;
using System.Text;
using Color.Localization;

namespace Color.Services;

/// <summary>
/// 不透明 RGB 颜色，内部唯一真值为三个字节。
/// Opaque RGB color whose single source of truth is three bytes.
/// </summary>
internal readonly record struct RgbColor(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public string RgbText => string.Create(
        CultureInfo.InvariantCulture,
        $"rgb({R}, {G}, {B})");

    public string HslText
    {
        get
        {
            var (h, s, l) = ColorCodec.ToHsl(this);
            var roundedH = Math.Round(h, 2, MidpointRounding.AwayFromZero);
            if (roundedH >= 360 || roundedH == 0)
            {
                roundedH = 0;
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"hsl({FormatHslComponent(roundedH)}, {FormatHslComponent(s)}%, {FormatHslComponent(l)}%)");
        }
    }

    private static string FormatHslComponent(double value)
    {
        var rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (rounded == 0)
        {
            rounded = 0; // 去掉 -0
        }

        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// 复制格式：HEX、RGB 或 HSL。
/// Copy format: HEX, RGB or HSL.
/// </summary>
internal enum CopyFormat
{
    Hex = 0,
    Rgb = 1,
    Hsl = 2,
}

/// <summary>
/// 色值解析与格式化。只处理不透明 RGB 三通道，解析失败返回可操作的中文原因。
/// Color parsing and formatting for opaque RGB only; failures return an actionable Chinese reason.
/// </summary>
internal static class ColorCodec
{
    public static bool TryParse(string? input, out RgbColor color, out string? error)
    {
        color = default;
        error = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = Strings.color_color_codec_029.CurrentValue;
            return false;
        }

        var text = input.Trim();
        if (text[0] == '#')
        {
            return TryParseHex(text, out color, out error);
        }

        var open = text.IndexOf('(');
        if (open > 0 && text[^1] == ')')
        {
            var name = text[..open].Trim();
            var body = text[(open + 1)..^1];
            if (name.Equals("rgb", StringComparison.OrdinalIgnoreCase))
            {
                return TryParseRgb(body, out color, out error);
            }

            if (name.Equals("hsl", StringComparison.OrdinalIgnoreCase))
            {
                return TryParseHsl(body, out color, out error);
            }

            error = Strings.color_color_codec_028.CurrentValue;
            return false;
        }

        error = Strings.color_color_codec_027.CurrentValue;
        return false;
    }

    public static string Format(RgbColor color, CopyFormat format) => format switch
    {
        CopyFormat.Rgb => color.RgbText,
        CopyFormat.Hsl => color.HslText,
        _ => color.Hex,
    };

    public static string FormatName(CopyFormat format) => format switch
    {
        CopyFormat.Rgb => "RGB",
        CopyFormat.Hsl => "HSL",
        _ => "HEX",
    };

    public static bool TryParseFormat(string? value, out CopyFormat format)
    {
        switch (value?.Trim().ToUpperInvariant())
        {
            case "HEX":
                format = CopyFormat.Hex;
                return true;
            case "RGB":
                format = CopyFormat.Rgb;
                return true;
            case "HSL":
                format = CopyFormat.Hsl;
                return true;
            default:
                format = CopyFormat.Hex;
                return false;
        }
    }

    /// <summary>
    /// 按标准 HSL 算法从 RGB 计算 HSL；无彩色时 H 与 S 均为 0，不产生 NaN。
    /// Converts RGB to HSL with the standard algorithm; achromatic colors report H=0 and S=0, never NaN.
    /// </summary>
    public static (double H, double S, double L) ToHsl(RgbColor color)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var l = (max + min) / 2.0;

        if (delta <= 0)
        {
            return (0, 0, l * 100.0);
        }

        var s = delta / (1.0 - Math.Abs((2.0 * l) - 1.0));
        double h;
        if (max == r)
        {
            h = 60.0 * (((g - b) / delta) % 6.0);
        }
        else if (max == g)
        {
            h = 60.0 * (((b - r) / delta) + 2.0);
        }
        else
        {
            h = 60.0 * (((r - g) / delta) + 4.0);
        }

        if (h < 0)
        {
            h += 360.0;
        }

        return (h, s * 100.0, l * 100.0);
    }

    /// <summary>
    /// 按标准 HSL 算法转换为 RGB；无彩色时忽略 H；字节转换使用中点远离零舍入。
    /// Converts HSL to RGB with the standard algorithm; hue is ignored when achromatic, and byte rounding uses midpoint away from zero.
    /// </summary>
    public static RgbColor FromHsl(double h, double s, double l)
    {
        h %= 360.0;
        if (h < 0)
        {
            h += 360.0;
        }

        var saturation = Math.Clamp(s, 0, 100) / 100.0;
        var lightness = Math.Clamp(l, 0, 100) / 100.0;

        if (saturation <= 0)
        {
            var gray = ToByte(lightness);
            return new RgbColor(gray, gray, gray);
        }

        var c = (1.0 - Math.Abs((2.0 * lightness) - 1.0)) * saturation;
        var x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        var m = lightness - (c / 2.0);

        double r1, g1, b1;
        if (h < 60)
        {
            (r1, g1, b1) = (c, x, 0);
        }
        else if (h < 120)
        {
            (r1, g1, b1) = (x, c, 0);
        }
        else if (h < 180)
        {
            (r1, g1, b1) = (0, c, x);
        }
        else if (h < 240)
        {
            (r1, g1, b1) = (0, x, c);
        }
        else if (h < 300)
        {
            (r1, g1, b1) = (x, 0, c);
        }
        else
        {
            (r1, g1, b1) = (c, 0, x);
        }

        return new RgbColor(ToByte(r1 + m), ToByte(g1 + m), ToByte(b1 + m));
    }

    private static byte ToByte(double normalized)
    {
        var value = Math.Round(normalized * 255.0, MidpointRounding.AwayFromZero);
        if (double.IsNaN(value) || value <= 0)
        {
            return 0;
        }

        if (value >= 255)
        {
            return 255;
        }

        return (byte)value;
    }

    private static bool TryParseHex(string text, out RgbColor color, out string? error)
    {
        color = default;
        var digits = text.AsSpan(1);
        if (digits.Length == 3)
        {
            if (!TryHex(digits[0], out var r) || !TryHex(digits[1], out var g) || !TryHex(digits[2], out var b))
            {
                error = Strings.color_color_codec_026.CurrentValue;
                return false;
            }

            color = new RgbColor((byte)((r << 4) | r), (byte)((g << 4) | g), (byte)((b << 4) | b));
            error = null;
            return true;
        }

        if (digits.Length == 6)
        {
            if (!TryHexByte(digits[0], digits[1], out var r)
                || !TryHexByte(digits[2], digits[3], out var g)
                || !TryHexByte(digits[4], digits[5], out var b))
            {
                error = Strings.color_color_codec_025.CurrentValue;
                return false;
            }

            color = new RgbColor(r, g, b);
            error = null;
            return true;
        }

        error = Strings.color_color_codec_024.CurrentValue;
        return false;
    }

    private static bool TryHex(char c, out int value)
    {
        if (c >= '0' && c <= '9')
        {
            value = c - '0';
            return true;
        }

        if (c >= 'a' && c <= 'f')
        {
            value = c - 'a' + 10;
            return true;
        }

        if (c >= 'A' && c <= 'F')
        {
            value = c - 'A' + 10;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryHexByte(char high, char low, out byte value)
    {
        if (TryHex(high, out var h) && TryHex(low, out var l))
        {
            value = (byte)((h << 4) | l);
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryParseRgb(string body, out RgbColor color, out string? error)
    {
        color = default;
        var parts = body.Split(',');
        if (parts.Length != 3)
        {
            error = Strings.color_color_codec_023.CurrentValue;
            return false;
        }

        Span<byte> values = stackalloc byte[3];
        for (var i = 0; i < 3; i++)
        {
            var part = parts[i].Trim();
            if (!TryParseUnsignedInteger(part, out var number))
            {
                error = Strings.color_color_codec_022.CurrentValue;
                return false;
            }

            if (number > 255)
            {
                error = Strings.color_color_codec_021.CurrentValue;
                return false;
            }

            values[i] = (byte)number;
        }

        color = new RgbColor(values[0], values[1], values[2]);
        error = null;
        return true;
    }

    private static bool TryParseHsl(string body, out RgbColor color, out string? error)
    {
        color = default;
        var parts = body.Split(',');
        if (parts.Length != 3)
        {
            error = Strings.color_color_codec_020.CurrentValue;
            return false;
        }

        var hPart = parts[0].Trim();
        if (!TryParseNumber(hPart, out var h))
        {
            error = Strings.color_color_codec_019.CurrentValue;
            return false;
        }

        if (h > 360)
        {
            error = Strings.color_color_codec_018.CurrentValue;
            return false;
        }

        var sPart = parts[1].Trim();
        var lPart = parts[2].Trim();
        if (!TryParsePercent(sPart, out var s))
        {
            error = Strings.color_color_codec_017.CurrentValue;
            return false;
        }

        if (!TryParsePercent(lPart, out var l))
        {
            error = Strings.color_color_codec_016.CurrentValue;
            return false;
        }

        if (s > 100)
        {
            error = Strings.color_color_codec_015.CurrentValue;
            return false;
        }

        if (l > 100)
        {
            error = Strings.color_color_codec_014.CurrentValue;
            return false;
        }

        if (h == 360)
        {
            h = 0;
        }

        color = FromHsl(h, s, l);
        error = null;
        return true;
    }

    private static bool TryParsePercent(string text, out double value)
    {
        value = 0;
        if (text.Length < 2 || text[^1] != '%')
        {
            return false;
        }

        return TryParseNumber(text[..^1].Trim(), out value);
    }

    private static bool TryParseUnsignedInteger(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }

            value = (value * 10) + (c - '0');
            if (value > 100000)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseNumber(string text, out double value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }

        var dot = -1;
        var digits = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '.')
            {
                if (dot >= 0)
                {
                    return false;
                }

                dot = i;
                continue;
            }

            if (c is < '0' or > '9')
            {
                return false;
            }

            digits++;
        }

        if (digits == 0 || (dot == 0) || (dot == text.Length - 1))
        {
            return false;
        }

        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }
}
