using Encode.Localization;

namespace Encode.Services;

/// <summary>面板打开时的初始状态：由命令输入解析得到。</summary>
public sealed record EncodeInitialState(CodecMode Mode, CodecDirection Direction, CharsetKind Charset, string Text);

/// <summary>
/// 优先按首词选择模式和方向，未指定时识别可解码的输入。
/// Prefer an explicit trigger and otherwise recognize encoded text.
/// </summary>
public static class EncodeInputParser
{
    public static string DefaultHint =>
        Strings.encode_encode_input_parser_031.CurrentValue;

    private static readonly (string Word, CodecMode Mode, CodecDirection Direction)[] Triggers =
    [
        ("encode", CodecMode.Base64, CodecDirection.Encode),
        ("decode", CodecMode.Base64, CodecDirection.Decode),
        ("enc", CodecMode.Base64, CodecDirection.Encode),
        ("base64", CodecMode.Base64, CodecDirection.Encode),
        ("编码转换", CodecMode.Base64, CodecDirection.Encode),
        ("解码", CodecMode.Base64, CodecDirection.Decode),
        ("hex", CodecMode.Hex, CodecDirection.Encode),
        ("urlencode", CodecMode.Url, CodecDirection.Encode),
        ("urldecode", CodecMode.Url, CodecDirection.Decode),
        ("url编码", CodecMode.Url, CodecDirection.Encode),
        ("url解码", CodecMode.Url, CodecDirection.Decode),
        ("unicode", CodecMode.Unicode, CodecDirection.Encode),
    ];

    internal static bool IsCandidate(string text) => TryDetect(text, out _, out _, out _);

    public static EncodeInitialState Parse(string? rawInput)
    {
        var text = rawInput ?? string.Empty;
        TryDetect(text, out var mode, out var direction, out var start);
        return new EncodeInitialState(mode, direction, CharsetKind.Utf8, text[start..]);
    }

    private static bool TryDetect(string text, out CodecMode mode, out CodecDirection direction, out int start)
    {
        foreach (var trigger in Triggers)
        {
            var length = trigger.Word.Length;
            if (text.StartsWith(trigger.Word, StringComparison.OrdinalIgnoreCase)
                && (text.Length == length || char.IsWhiteSpace(text[length])))
            {
                mode = trigger.Mode;
                direction = trigger.Direction;
                start = text.Length == length ? length : length + 1;
                return true;
            }
        }

        start = 0;
        mode = CodecMode.Base64;
        direction = CodecDirection.Encode;
        // 只猜测短且特征明确的编码内容，长文本仍可使用显式前缀。
        if (text.Length is < 3 or > 4096)
            return false;

        var span = text.AsSpan();
        if (text.StartsWith(@"\u", StringComparison.Ordinal) && text.Length >= 6
            && !span.Slice(2, 4).ContainsAnyExcept("0123456789abcdefABCDEF"))
            mode = CodecMode.Unicode;
        else if (IsUrlComponent(span))
            mode = CodecMode.Url;
        else if (IsHexBytes(span))
            mode = CodecMode.Hex;
        else if (!IsBase64Text(span))
            return false;

        direction = CodecDirection.Decode;
        return true;
    }

    private static bool IsUrlComponent(ReadOnlySpan<char> text)
    {
        var escaped = false;
        var hasLetter = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%')
            {
                if (i + 2 >= text.Length || !char.IsAsciiHexDigit(text[i + 1]) || !char.IsAsciiHexDigit(text[i + 2]))
                    return false;
                escaped = true;
                i += 2;
            }
            else if (char.IsAsciiLetter(text[i]))
                hasLetter = true;
            else if (!char.IsAsciiDigit(text[i]) && text[i] is not ('-' or '_' or '.' or '~' or '+'))
                return false;
        }
        return escaped && (hasLetter || text[0] == '%');
    }

    private static bool IsHexBytes(ReadOnlySpan<char> text)
    {
        if (text.Length < 8 || text[2] != ' ')
            return false;
        while (text.Length >= 2)
        {
            if (!char.IsAsciiHexDigit(text[0]) || !char.IsAsciiHexDigit(text[1]))
                return false;
            if (text.Length == 2)
                return true;
            if (text[2] != ' ')
                return false;
            text = text[3..];
        }
        return false;
    }

    private static bool IsBase64Text(ReadOnlySpan<char> text)
    {
        if (text.Length < 8 || text.Length % 4 != 0 || text.ContainsAny(" \r\n\t"))
            return false;
        Span<byte> bytes = stackalloc byte[text.Length / 4 * 3];
        if (!Convert.TryFromBase64Chars(text, bytes, out var count))
            return false;
        var decoded = bytes[..count];
        if (!System.Text.Unicode.Utf8.IsValid(decoded))
            return false;
        foreach (var b in decoded)
        {
            if (b is < 32 and not (9 or 10 or 13) or 127)
                return false;
        }
        return true;
    }
}
