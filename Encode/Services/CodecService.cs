using System.Text;
using Encode.Localization;

namespace Encode.Services;

/// <summary>转换模式。</summary>
public enum CodecMode
{
    Base64 = 0,
    Hex = 1,
    Url = 2,
    Unicode = 3,
}

/// <summary>转换方向。</summary>
public enum CodecDirection
{
    Encode = 0,
    Decode = 1,
}

/// <summary>输入 / 输出上限与手动执行阈值（均按 UTF-8 字节计）。</summary>
public static class CodecLimits
{
    public const int ManualThresholdUtf8Bytes = 64 * 1024;
    public const int MaxInputUtf8Bytes = 1024 * 1024;
    public const int MaxOutputUtf8Bytes = 8 * 1024 * 1024;
    public const int MaxOutputChars = 8 * 1024 * 1024;
}

/// <summary>一次转换请求：模式、方向、字符集与原文。</summary>
public sealed record CodecRequest(CodecMode Mode, CodecDirection Direction, CharsetKind Charset, string Text);

/// <summary>带位置的错误。<see cref="Position"/> 为 0 起始位置（字符下标或字节下标，由消息说明）。</summary>
public sealed record CodecError(string Message, int Position);

/// <summary>转换结果：成功时带完整结果文本，失败时只带错误，绝不返回半截结果。</summary>
public sealed record CodecResult
{
    public bool Success { get; init; }

    public string Value { get; init; } = string.Empty;

    public CodecError? Error { get; init; }

    /// <summary>本次转换涉及的字节数：编码为编码后的字节数，解码为解码出的字节数。</summary>
    public int ByteCount { get; init; }

    // 交换时，下一轮输入上限按结果文本的 UTF-8 大小计算。
    internal int OutputUtf8Bytes { get; private init; }

    /// <summary>解码结果是否含 NUL（U+0000）字符；含 NUL 的文本不可安全复制到剪贴板。</summary>
    public bool HasNul { get; init; }

    public static CodecResult Ok(string value, int byteCount, bool hasNul = false) => new()
    {
        Success = true,
        Value = value,
        OutputUtf8Bytes = Encoding.UTF8.GetByteCount(value),
        ByteCount = byteCount,
        HasNul = hasNul,
    };

    public static CodecResult Fail(string message, int position) => new()
    {
        Success = false,
        Error = new CodecError(message, position < 0 ? 0 : position),
    };
}

/// <summary>
/// 纯函数式编解码服务：Base64、HEX、URL 组件、Unicode 转义的双向转换。
/// Pure codec service for Base64, HEX, URL component and Unicode escape conversions in both directions.
/// </summary>
public static class CodecService
{
    private const string HexDigits = "0123456789ABCDEF";

    public static CodecResult Convert(CodecRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var text = request.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return CodecResult.Ok(string.Empty, 0);
        }

        if (text.Length > CodecLimits.MaxInputUtf8Bytes
            || Encoding.UTF8.GetByteCount(text) > CodecLimits.MaxInputUtf8Bytes)
        {
            return CodecResult.Fail(
                Strings.encode_codec_service_030.CurrentValue,
                0);
        }

        return request.Mode switch
        {
            CodecMode.Base64 => request.Direction == CodecDirection.Encode
                ? EncodeBase64(text, request.Charset, cancellationToken)
                : DecodeBase64(text, request.Charset, cancellationToken),
            CodecMode.Hex => request.Direction == CodecDirection.Encode
                ? EncodeHex(text, request.Charset, cancellationToken)
                : DecodeHex(text, request.Charset, cancellationToken),
            CodecMode.Url => request.Direction == CodecDirection.Encode
                ? EncodeUrl(text, cancellationToken)
                : DecodeUrl(text, cancellationToken),
            CodecMode.Unicode => request.Direction == CodecDirection.Encode
                ? EncodeUnicode(text, cancellationToken)
                : DecodeUnicode(text, cancellationToken),
            _ => CodecResult.Fail(Strings.encode_codec_service_029.CurrentValue, 0),
        };
    }

    // ── Base64 ──────────────────────────────────────────────────────────────

    private static CodecResult EncodeBase64(string text, CharsetKind charset, CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            bytes = CharsetFactory.Create(charset).GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            return EncodeFailure(ex, charset);
        }

        ct.ThrowIfCancellationRequested();
        var value = System.Convert.ToBase64String(bytes);
        return Complete(value, bytes.Length, hasNul: false, ct);
    }

    private static CodecResult DecodeBase64(string text, CharsetKind charset, CancellationToken ct)
    {
        var cleaned = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (IsAsciiWhitespace(c))
            {
                continue;
            }

            if (c is '-' or '_')
            {
                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_028.CurrentValue, i, c),
                    i);
            }

            if (!IsBase64Char(c))
            {
                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_027.CurrentValue, i, c),
                    i);
            }

            cleaned.Append(c);
        }

        if (cleaned.Length == 0)
        {
            return CodecResult.Ok(string.Empty, 0);
        }

        if (cleaned.Length % 4 != 0)
        {
            return CodecResult.Fail(
                string.Format(Strings.encode_codec_service_026.CurrentValue, cleaned.Length),
                0);
        }

        var firstPad = -1;
        for (var i = 0; i < cleaned.Length; i++)
        {
            if (cleaned[i] == '=')
            {
                if (firstPad < 0)
                {
                    firstPad = i;
                }
            }
            else if (firstPad >= 0)
            {
                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_025.CurrentValue, i),
                    i);
            }
        }

        if (firstPad >= 0 && firstPad < cleaned.Length - 2)
        {
            return CodecResult.Fail(
                Strings.encode_codec_service_024.CurrentValue,
                firstPad);
        }

        byte[] bytes;
        try
        {
            bytes = System.Convert.FromBase64String(cleaned.ToString());
        }
        catch (FormatException)
        {
            return CodecResult.Fail(Strings.encode_codec_service_023.CurrentValue, 0);
        }

        ct.ThrowIfCancellationRequested();
        return DecodeBytes(bytes, charset, ct);
    }

    // ── HEX ─────────────────────────────────────────────────────────────────

    private static CodecResult EncodeHex(string text, CharsetKind charset, CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            bytes = CharsetFactory.Create(charset).GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            return EncodeFailure(ex, charset);
        }

        var builder = new StringBuilder(bytes.Length * 3);
        for (var i = 0; i < bytes.Length; i++)
        {
            if ((i & 0x1FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                if (builder.Length > CodecLimits.MaxOutputChars)
                {
                    return OutputTooLarge();
                }
            }

            if (i > 0)
            {
                builder.Append(' ');
            }

            var b = bytes[i];
            builder.Append(HexDigits[b >> 4]);
            builder.Append(HexDigits[b & 0x0F]);
        }

        return Complete(builder.ToString(), bytes.Length, hasNul: false, ct);
    }

    private static CodecResult DecodeHex(string text, CharsetKind charset, CancellationToken ct)
    {
        var bytes = new List<byte>(text.Length / 2);
        var high = -1;
        var highPosition = -1;

        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 0x1FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var c = text[i];
            if (IsAsciiWhitespace(c))
            {
                if (high >= 0)
                {
                    return CodecResult.Fail(
                        string.Format(Strings.encode_codec_service_022.CurrentValue, i),
                        i);
                }

                continue;
            }

            if (high < 0 && c == '0' && i + 1 < text.Length && text[i + 1] is 'x' or 'X')
            {
                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_021.CurrentValue, i),
                    i);
            }

            var nibble = HexValue(c);
            if (nibble < 0)
            {
                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_020.CurrentValue, i, c),
                    i);
            }

            if (high < 0)
            {
                high = nibble;
                highPosition = i;
            }
            else
            {
                bytes.Add((byte)((high << 4) | nibble));
                high = -1;
            }
        }

        if (high >= 0)
        {
            return CodecResult.Fail(
                string.Format(Strings.encode_codec_service_019.CurrentValue, highPosition),
                highPosition);
        }

        if (bytes.Count == 0)
        {
            return CodecResult.Ok(string.Empty, 0);
        }

        ct.ThrowIfCancellationRequested();
        return DecodeBytes(bytes.ToArray(), charset, ct);
    }

    // ── URL 组件 ────────────────────────────────────────────────────────────

    private static CodecResult EncodeUrl(string text, CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            bytes = CharsetFactory.Create(CharsetKind.Utf8).GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            return EncodeFailure(ex, CharsetKind.Utf8);
        }

        var builder = new StringBuilder(bytes.Length * 3);
        for (var i = 0; i < bytes.Length; i++)
        {
            if ((i & 0x1FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                if (builder.Length > CodecLimits.MaxOutputChars)
                {
                    return OutputTooLarge();
                }
            }

            var b = bytes[i];
            if (IsUnreserved(b))
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%');
                builder.Append(HexDigits[b >> 4]);
                builder.Append(HexDigits[b & 0x0F]);
            }
        }

        return Complete(builder.ToString(), bytes.Length, hasNul: false, ct);
    }

    private static CodecResult DecodeUrl(string text, CancellationToken ct)
    {
        var utf8 = CharsetFactory.Create(CharsetKind.Utf8);
        var bytes = new List<byte>(text.Length);
        var chunk = new byte[4];

        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 0x1FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var c = text[i];
            if (c == '%')
            {
                if (i + 2 >= text.Length)
                {
                    return CodecResult.Fail(
                        string.Format(Strings.encode_codec_service_018.CurrentValue, i),
                        i);
                }

                var high = HexValue(text[i + 1]);
                var low = HexValue(text[i + 2]);
                if (high < 0 || low < 0)
                {
                    return CodecResult.Fail(
                        string.Format(Strings.encode_codec_service_017.CurrentValue, i),
                        i);
                }

                bytes.Add((byte)((high << 4) | low));
                i += 2;
            }
            else if (c < 0x80)
            {
                bytes.Add((byte)c);
            }
            else
            {
                var start = i;
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(c))
                {
                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_016.CurrentValue, start),
                    start);
                }

                int written;
                try
                {
                    written = utf8.GetBytes(text, start, i - start + 1, chunk, 0);
                }
                catch (EncoderFallbackException ex)
                {
                    var position = ex.Index >= start ? ex.Index : start;
                    return CodecResult.Fail(
                        string.Format(Strings.encode_codec_service_015.CurrentValue, position),
                        position);
                }

                for (var k = 0; k < written; k++)
                {
                    bytes.Add(chunk[k]);
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        var raw = bytes.ToArray();
        string decoded;
        try
        {
            decoded = utf8.GetString(raw);
        }
        catch (DecoderFallbackException ex)
        {
            var position = ex.Index >= 0 ? ex.Index : 0;
            return CodecResult.Fail(
                string.Format(Strings.encode_codec_service_014.CurrentValue, position + 1),
                position);
        }

        var hasNul = decoded.IndexOf('\0') >= 0;
        return Complete(decoded, raw.Length, hasNul, ct);
    }

    // ── Unicode 转义 ────────────────────────────────────────────────────────

    private static CodecResult EncodeUnicode(string text, CancellationToken ct)
    {
        var builder = new StringBuilder(text.Length * 6);
        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 0x1FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                if (builder.Length > CodecLimits.MaxOutputChars)
                {
                    return OutputTooLarge();
                }
            }

            var c = text[i];
            builder.Append('\\');
            builder.Append('u');
            builder.Append(HexDigits[(c >> 12) & 0x0F]);
            builder.Append(HexDigits[(c >> 8) & 0x0F]);
            builder.Append(HexDigits[(c >> 4) & 0x0F]);
            builder.Append(HexDigits[c & 0x0F]);
        }

        return Complete(builder.ToString(), text.Length * 2, hasNul: false, ct);
    }

    private static CodecResult DecodeUnicode(string text, CancellationToken ct)
    {
        var builder = new StringBuilder(text.Length);
        var pendingHighPosition = -1;

        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 0x1FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var c = text[i];
            int position;
            char produced;

            if (c == '\\')
            {
                if (i + 1 >= text.Length)
                {
                    return CodecResult.Fail(
                        string.Format(Strings.encode_codec_service_013.CurrentValue, i),
                        i);
                }

                var next = text[i + 1];
                if (next == '\\')
                {
                    produced = '\\';
                    position = i;
                    i += 1;
                }
                else if (next == 'u')
                {
                    if (i + 5 >= text.Length)
                    {
                        return CodecResult.Fail(
                            string.Format(Strings.encode_codec_service_012.CurrentValue, i),
                            i);
                    }

                    var codeUnit = 0;
                    for (var k = 0; k < 4; k++)
                    {
                        var nibble = HexValue(text[i + 2 + k]);
                        if (nibble < 0)
                        {
                            return CodecResult.Fail(
                                string.Format(Strings.encode_codec_service_011.CurrentValue, i + 2 + k),
                                i + 2 + k);
                        }

                        codeUnit = (codeUnit << 4) | nibble;
                    }

                    produced = (char)codeUnit;
                    position = i;
                    i += 5;
                }
                else
                {
                    return CodecResult.Fail(
                        string.Format(Strings.encode_codec_service_010.CurrentValue, i, next),
                        i);
                }
            }
            else
            {
                produced = c;
                position = i;
            }

            if (pendingHighPosition >= 0)
            {
                if (char.IsLowSurrogate(produced))
                {
                    pendingHighPosition = -1;
                    builder.Append(produced);
                    continue;
                }

                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_009.CurrentValue, pendingHighPosition),
                    pendingHighPosition);
            }

            if (char.IsHighSurrogate(produced))
            {
                pendingHighPosition = position;
                builder.Append(produced);
                continue;
            }

            if (char.IsLowSurrogate(produced))
            {
                return CodecResult.Fail(
                    string.Format(Strings.encode_codec_service_008.CurrentValue, position),
                    position);
            }

            builder.Append(produced);

            if (builder.Length > CodecLimits.MaxOutputChars)
            {
                return OutputTooLarge();
            }
        }

        if (pendingHighPosition >= 0)
        {
            return CodecResult.Fail(
                string.Format(Strings.encode_codec_service_007.CurrentValue, pendingHighPosition),
                pendingHighPosition);
        }

        var decodedText = builder.ToString();
        var hasNul = decodedText.IndexOf('\0') >= 0;
        return Complete(decodedText, decodedText.Length * 2, hasNul, ct);
    }

    // ── 公共辅助 ────────────────────────────────────────────────────────────

    private static CodecResult DecodeBytes(byte[] bytes, CharsetKind charset, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string decoded;
        try
        {
            decoded = CharsetFactory.Create(charset).GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            var position = ex.Index >= 0 ? ex.Index : 0;
            return CodecResult.Fail(
                string.Format(Strings.encode_codec_service_006.CurrentValue, position + 1, CharsetFactory.DisplayName(charset)),
                position);
        }

        var hasNul = decoded.IndexOf('\0') >= 0;
        return Complete(decoded, bytes.Length, hasNul, ct);
    }

    private static CodecResult EncodeFailure(EncoderFallbackException ex, CharsetKind charset)
    {
        var position = ex.Index >= 0 ? ex.Index : 0;
        return CodecResult.Fail(
            string.Format(Strings.encode_codec_service_005.CurrentValue, position, CharsetFactory.DisplayName(charset)),
            position);
    }

    private static CodecResult Complete(string value, int byteCount, bool hasNul, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (value.Length > CodecLimits.MaxOutputChars)
        {
            return OutputTooLarge();
        }

        var result = CodecResult.Ok(value, byteCount, hasNul);
        return result.OutputUtf8Bytes > CodecLimits.MaxOutputUtf8Bytes ? OutputTooLarge() : result;
    }

    private static CodecResult OutputTooLarge() =>
        CodecResult.Fail(
            Strings.encode_codec_service_004.CurrentValue,
            0);

    private static bool IsAsciiWhitespace(char c) =>
        c is ' ' or '\t' or '\r' or '\n' or '\f' or '\v';

    private static bool IsBase64Char(char c) =>
        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/' or '=';

    private static bool IsUnreserved(byte b) =>
        b is >= (byte)'A' and <= (byte)'Z'
            or >= (byte)'a' and <= (byte)'z'
            or >= (byte)'0' and <= (byte)'9'
            or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~';

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1,
    };
}
