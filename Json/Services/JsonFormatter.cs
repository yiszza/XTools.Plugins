using System.Text;
using System.Text.Json;
using Json.Localization;

namespace Json.Services;

/// <summary>右侧文本输出的格式。</summary>
public enum JsonOutputMode
{
    /// <summary>两空格缩进的多行格式。</summary>
    Pretty,

    /// <summary>删除字符串外全部 JSON 空白的单行格式。</summary>
    Compact,
}

/// <summary>一次输入处理的结果类别。</summary>
public enum JsonResultKind
{
    /// <summary>输入为空或仅含空白。</summary>
    Empty,

    /// <summary>JSON 有效，并已生成输出文本与解析文档。</summary>
    Success,

    /// <summary>输入过大、语法无效或格式化输出超过上限。</summary>
    Error,
}

/// <summary>结构化错误分类。</summary>
public enum JsonErrorKind
{
    /// <summary>无错误。</summary>
    None,

    /// <summary>输入 UTF-8 字节数超过 2 MiB。</summary>
    TooLargeInput,

    /// <summary>格式化输出超过 8 MiB。</summary>
    OutputTooLarge,

    /// <summary>嵌套超过 128 层。</summary>
    MaxDepth,

    /// <summary>对象或数组存在尾随逗号。</summary>
    TrailingComma,

    /// <summary>输入包含 JSON 不允许的注释。</summary>
    Comment,

    /// <summary>存在多个根值或根值后的多余内容。</summary>
    MultipleRoots,

    /// <summary>输入在值、字符串或容器结束前截断。</summary>
    UnexpectedEnd,

    /// <summary>其它 JSON 语法错误。</summary>
    Syntax,
}

/// <summary>结构化错误：短提示、一基行列与编辑器 UTF-16 偏移。</summary>
public sealed record JsonError
{
    /// <summary>错误类别。</summary>
    public required JsonErrorKind Kind { get; init; }

    /// <summary>面向用户的短提示，不包含用户原文。</summary>
    public required string Message { get; init; }

    /// <summary>是否存在可点击定位的位置。</summary>
    public bool HasLocation { get; init; }

    /// <summary>一基行号。</summary>
    public int Line { get; init; }

    /// <summary>一基列号（按编辑框 UTF-16 代码单元计）。</summary>
    public int Column { get; init; }

    /// <summary>编辑框中的 UTF-16 偏移，范围为 0 到原文长度。</summary>
    public int Offset { get; init; }

    /// <summary>错误是否位于文件末尾。</summary>
    public bool IsAtEnd { get; init; }
}

/// <summary>输入大小与实时/手动阈值判定。</summary>
public readonly record struct JsonInputMetrics(
    int Utf8Bytes,
    bool ExactBytes,
    bool ExceedsMax,
    bool ExceedsManualThreshold,
    bool IsBlank);

/// <summary>
/// 一次 JSON 处理结果。成功结果持有 <see cref="JsonDocument"/>，树视图与该文档共享解析结果；
/// 替换或结束预览时必须先解绑树，再调用 <see cref="Dispose"/> 释放文档。
/// </summary>
public sealed class JsonFormatResult : IDisposable
{
    private JsonDocument? _document;

    private JsonFormatResult(
        JsonResultKind kind,
        int utf8Bytes,
        string? output,
        JsonError? error,
        JsonDocument? document)
    {
        Kind = kind;
        Utf8Bytes = utf8Bytes;
        Output = output;
        Error = error;
        _document = document;
    }

    /// <summary>结果类别。</summary>
    public JsonResultKind Kind { get; }

    /// <summary>输入原文的 UTF-8 字节数；原文超过 2 MiB 且未完整计数时可能小于实际值。</summary>
    public int Utf8Bytes { get; }

    /// <summary>成功时的输出文本；错误或空输入时为 <see langword="null"/>。</summary>
    public string? Output { get; }

    /// <summary>失败时的结构化错误。</summary>
    public JsonError? Error { get; }

    /// <summary>成功时的解析文档；释放后为 <see langword="null"/>。</summary>
    public JsonDocument? Document => _document;

    /// <summary>是否为成功结果。</summary>
    public bool IsSuccess => Kind == JsonResultKind.Success;

    /// <summary>立即释放解析文档（例如输入超过 256 KiB、树功能关闭时）。</summary>
    public void ReleaseDocument()
    {
        Interlocked.Exchange(ref _document, null)?.Dispose();
    }

    /// <inheritdoc />
    public void Dispose() => ReleaseDocument();

    internal static JsonFormatResult Empty(int utf8Bytes) =>
        new(JsonResultKind.Empty, utf8Bytes, output: null, error: null, document: null);

    internal static JsonFormatResult Success(
        int utf8Bytes,
        string output,
        JsonDocument document) =>
        new(JsonResultKind.Success, utf8Bytes, output, error: null, document);

    internal static JsonFormatResult Failure(int utf8Bytes, JsonError error) =>
        new(JsonResultKind.Error, utf8Bytes, output: null, error, document: null);
}

/// <summary>
/// JSON 校验、格式化与压缩服务。校验使用 System.Text.Json 严格单根解析（无尾逗号、无注释、最大深度 128），
/// 再通过有限状态扫描只处理字符串外的空白，保留重复键、顺序、数值字面量与转义写法。
/// </summary>
public static class JsonFormatter
{
    /// <summary>最大输入 UTF-8 字节数：2 MiB。</summary>
    public const int MaxInputBytes = 2 * 1024 * 1024;

    /// <summary>超过该 UTF-8 字节数（256 KiB）后停止实时预览并关闭树，改为手动执行。</summary>
    public const int ManualThresholdBytes = 256 * 1024;

    /// <summary>格式化输出上限：8 MiB。</summary>
    public const int MaxFormattedBytes = 8 * 1024 * 1024;

    /// <summary>最大嵌套深度。</summary>
    public const int MaxDepth = 128;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>测量输入 UTF-8 大小及阈值状态。</summary>
    public static JsonInputMetrics MeasureInput(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length > MaxInputBytes)
        {
            // UTF-8 字节数始终不少于 UTF-16 代码单元数，因此可直接有界拒绝而无需扫描巨大文本。
            return new JsonInputMetrics(
                MaxInputBytes + 1,
                ExactBytes: false,
                ExceedsMax: true,
                ExceedsManualThreshold: true,
                IsBlank: false);
        }

        var bytes = StrictUtf8.GetByteCount(text);
        var exceedsMax = bytes > MaxInputBytes;
        var isBlank = !exceedsMax && string.IsNullOrWhiteSpace(text);
        return new JsonInputMetrics(
            bytes,
            ExactBytes: true,
            ExceedsMax: exceedsMax,
            ExceedsManualThreshold: bytes > ManualThresholdBytes,
            IsBlank: isBlank);
    }

    /// <summary>
    /// 校验原文并生成指定模式的输出。取消令牌触发时抛出 <see cref="OperationCanceledException"/>。
    /// </summary>
    public static JsonFormatResult Format(
        string text,
        JsonOutputMode mode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();

        var metrics = MeasureInput(text);
        if (metrics.ExceedsMax)
        {
            return JsonFormatResult.Failure(
                metrics.Utf8Bytes,
                new JsonError
                {
                    Kind = JsonErrorKind.TooLargeInput,
                    Message = Strings.json_json_formatter_015.CurrentValue,
                });
        }

        if (metrics.IsBlank)
        {
            return JsonFormatResult.Empty(metrics.Utf8Bytes);
        }

        var options = new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = MaxDepth,
        };

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, options);
        }
        catch (JsonException ex)
        {
            return JsonFormatResult.Failure(metrics.Utf8Bytes, MapJsonException(ex, text));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scan = Scan(text, mode, cancellationToken);
            return JsonFormatResult.Success(metrics.Utf8Bytes, scan.Text, document);
        }
        catch (UnpairedSurrogateException ex)
        {
            document.Dispose();
            var prefix = text.AsSpan(0, ex.Offset);
            return JsonFormatResult.Failure(metrics.Utf8Bytes, new JsonError
            {
                Kind = JsonErrorKind.Syntax,
                Message = Strings.json_json_formatter_014.CurrentValue,
                HasLocation = true,
                Offset = ex.Offset,
                Line = prefix.Count('\n') + 1,
                Column = ex.Offset - prefix.LastIndexOf('\n'),
            });
        }
        catch (OutputTooLargeException)
        {
            document.Dispose();
            return JsonFormatResult.Failure(
                metrics.Utf8Bytes,
                new JsonError
                {
                    Kind = JsonErrorKind.OutputTooLarge,
                    Message = Strings.json_json_formatter_013.CurrentValue,
                });
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static ScannedOutput Scan(string text, JsonOutputMode mode, CancellationToken cancellationToken)
    {
        var pretty = mode == JsonOutputMode.Pretty;
        var builder = new StringBuilder(Math.Min(text.Length + 32, 1 << 20));
        var bytes = 0;
        var depth = 0;
        var lastSignificant = '\0';
        var length = text.Length;
        var index = 0;
        var steps = 0;

        while (index < length)
        {
            if ((++steps & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var c = text[index];
            if (IsJsonWhitespace(c))
            {
                index++;
                continue;
            }

            if (c == '"')
            {
                var end = FindStringEnd(text, index);
                AppendSpan(builder, text.AsSpan(index, end - index), ref bytes);
                lastSignificant = '"';
                index = end;
                continue;
            }

            if (c is '{' or '[')
            {
                AppendChar(builder, c, ref bytes);
                lastSignificant = c;
                if (pretty)
                {
                    var next = NextNonWhitespace(text, index + 1);
                    var close = c == '{' ? '}' : ']';
                    if (next >= length || text[next] != close)
                    {
                        depth++;
                        AppendNewlineIndent(builder, depth, ref bytes);
                    }
                }

                index++;
                continue;
            }

            if (c is '}' or ']')
            {
                if (pretty)
                {
                    var matchingOpen = c == '}' ? '{' : '[';
                    if (lastSignificant != matchingOpen)
                    {
                        if (depth > 0)
                        {
                            depth--;
                        }

                        AppendNewlineIndent(builder, depth, ref bytes);
                    }
                }

                AppendChar(builder, c, ref bytes);
                lastSignificant = c;
                index++;
                continue;
            }

            if (c == ',')
            {
                AppendChar(builder, ',', ref bytes);
                lastSignificant = ',';
                if (pretty)
                {
                    AppendNewlineIndent(builder, depth, ref bytes);
                }

                index++;
                continue;
            }

            if (c == ':')
            {
                AppendChar(builder, ':', ref bytes);
                if (pretty)
                {
                    AppendChar(builder, ' ', ref bytes);
                }

                lastSignificant = ':';
                index++;
                continue;
            }

            // 数字、true、false、null 等字面量按原样连续复制。
            var start = index;
            while (index < length)
            {
                var t = text[index];
                if (IsJsonWhitespace(t) || t is '{' or '}' or '[' or ']' or ',' or ':' or '"')
                {
                    break;
                }

                index++;
            }

            if (index == start)
            {
                index++;
            }

            AppendSpan(builder, text.AsSpan(start, index - start), ref bytes);
            lastSignificant = text[index - 1];
        }

        return new ScannedOutput(builder.ToString(), bytes);
    }

    private static int FindStringEnd(string text, int quoteIndex)
    {
        var index = quoteIndex + 1;
        while (index < text.Length)
        {
            var c = text[index];
            if (c == '\\')
            {
                // Parse 已检查四位十六进制语法，但读取属性名或字符串时才检查代理对。
                if (text[index + 1] == 'u')
                {
                    var unit = ReadUnicodeEscape(text, index);
                    if (char.IsLowSurrogate(unit))
                    {
                        throw new UnpairedSurrogateException(index);
                    }

                    if (char.IsHighSurrogate(unit))
                    {
                        var next = index + 6;
                        if (!text.AsSpan(next).StartsWith("\\u", StringComparison.Ordinal)
                            || !char.IsLowSurrogate(ReadUnicodeEscape(text, next)))
                        {
                            throw new UnpairedSurrogateException(index);
                        }

                        index = next + 6;
                        continue;
                    }

                    index += 6;
                    continue;
                }

                index += 2;
                continue;
            }

            index++;
            if (c == '"')
            {
                break;
            }
        }

        return Math.Min(index, text.Length);
    }

    private static char ReadUnicodeEscape(string text, int offset) =>
        (char)ushort.Parse(text.AsSpan(offset + 2, 4), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture);

    private static int NextNonWhitespace(string text, int index)
    {
        while (index < text.Length && IsJsonWhitespace(text[index]))
        {
            index++;
        }

        return index;
    }

    private static int PreviousNonWhitespace(string text, int index)
    {
        while (index >= 0 && IsJsonWhitespace(text[index]))
        {
            index--;
        }

        return index;
    }

    private static bool IsJsonWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static void AppendChar(StringBuilder builder, char c, ref int bytes)
    {
        if (bytes + 1 > MaxFormattedBytes)
        {
            throw new OutputTooLargeException();
        }

        builder.Append(c);
        bytes += 1;
    }

    private static void AppendSpan(StringBuilder builder, ReadOnlySpan<char> span, ref int bytes)
    {
        if (span.IsEmpty)
        {
            return;
        }

        var count = CountUtf8Bytes(span);
        if (bytes + count > MaxFormattedBytes)
        {
            throw new OutputTooLargeException();
        }

        builder.Append(span);
        bytes += count;
    }

    private static void AppendNewlineIndent(StringBuilder builder, int depth, ref int bytes)
    {
        var count = 1 + (depth * 2);
        if (bytes + count > MaxFormattedBytes)
        {
            throw new OutputTooLargeException();
        }

        builder.Append('\n');
        if (depth > 0)
        {
            builder.Append(' ', depth * 2);
        }

        bytes += count;
    }

    private static int CountUtf8Bytes(ReadOnlySpan<char> span)
    {
        var bytes = 0;
        var pendingHighSurrogate = false;
        foreach (var c in span)
        {
            if (char.IsHighSurrogate(c))
            {
                if (pendingHighSurrogate)
                {
                    bytes += 3;
                }

                pendingHighSurrogate = true;
            }
            else if (char.IsLowSurrogate(c))
            {
                if (pendingHighSurrogate)
                {
                    bytes += 4;
                    pendingHighSurrogate = false;
                }
                else
                {
                    bytes += 3;
                }
            }
            else
            {
                if (pendingHighSurrogate)
                {
                    bytes += 3;
                    pendingHighSurrogate = false;
                }

                bytes += c <= 0x7F ? 1 : c <= 0x7FF ? 2 : 3;
            }
        }

        if (pendingHighSurrogate)
        {
            bytes += 3;
        }

        return bytes;
    }

    private static JsonError MapJsonException(JsonException exception, string text)
    {
        var lineZero = exception.LineNumber ?? 0;
        var byteZero = exception.BytePositionInLine ?? 0;
        var position = MapPosition(text, lineZero, byteZero);
        var message = exception.Message;
        var kind = ClassifyError(message, text, position.Offset);
        var friendly = kind switch
        {
            JsonErrorKind.MaxDepth => Strings.json_json_formatter_012.CurrentValue,
            JsonErrorKind.TrailingComma => Strings.json_json_formatter_011.CurrentValue,
            JsonErrorKind.Comment => Strings.json_json_formatter_010.CurrentValue,
            JsonErrorKind.MultipleRoots => Strings.json_json_formatter_009.CurrentValue,
            JsonErrorKind.UnexpectedEnd => Strings.json_json_formatter_008.CurrentValue,
            JsonErrorKind.Syntax => ClassifySyntaxMessage(message),
            _ => Strings.json_json_formatter_007.CurrentValue,
        };

        return new JsonError
        {
            Kind = kind,
            Message = friendly,
            HasLocation = true,
            Line = position.Line,
            Column = position.Column,
            Offset = position.Offset,
            IsAtEnd = position.IsAtEnd,
        };
    }

    private static JsonErrorKind ClassifyError(string message, string text, int offset)
    {
        if (message.Contains("maximum configured depth", StringComparison.OrdinalIgnoreCase)
            || message.Contains("maximum depth", StringComparison.OrdinalIgnoreCase))
        {
            return JsonErrorKind.MaxDepth;
        }

        if (message.Contains("trailing comma", StringComparison.OrdinalIgnoreCase))
        {
            return JsonErrorKind.TrailingComma;
        }

        if (message.Contains("single JSON value", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Additional text", StringComparison.OrdinalIgnoreCase)
            || message.Contains("after finished reading JSON content", StringComparison.OrdinalIgnoreCase))
        {
            return JsonErrorKind.MultipleRoots;
        }

        var safeOffset = Math.Clamp(offset, 0, text.Length);
        var previous = PreviousNonWhitespace(text, safeOffset - 1);
        var next = NextNonWhitespace(text, safeOffset);
        if (previous >= 0 && text[previous] == ','
            && next < text.Length && text[next] is '}' or ']')
        {
            return JsonErrorKind.TrailingComma;
        }

        if (message.Contains("comment", StringComparison.OrdinalIgnoreCase)
            || LooksLikeComment(text, safeOffset))
        {
            return JsonErrorKind.Comment;
        }

        if (message.Contains("end of data", StringComparison.OrdinalIgnoreCase)
            || message.Contains("depth to be zero", StringComparison.OrdinalIgnoreCase)
            || message.Contains("end of the JSON payload", StringComparison.OrdinalIgnoreCase)
            || safeOffset >= text.Length)
        {
            return JsonErrorKind.UnexpectedEnd;
        }

        return JsonErrorKind.Syntax;
    }

    private static bool LooksLikeComment(string text, int offset)
    {
        if (offset < 0 || offset >= text.Length || text[offset] != '/')
        {
            return false;
        }

        var next = NextNonWhitespace(text, offset + 1);
        return next < text.Length && text[next] is '/' or '*';
    }

    private static string ClassifySyntaxMessage(string message)
    {
        if (message.Contains("property name", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.json_json_formatter_006.CurrentValue;
        }

        if (message.Contains("property name separator", StringComparison.OrdinalIgnoreCase)
            || message.Contains("':'", StringComparison.Ordinal))
        {
            return Strings.json_json_formatter_005.CurrentValue;
        }

        if (message.Contains("invalid start of a value", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Expected a value", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.json_json_formatter_004.CurrentValue;
        }

        if (message.Contains("invalid after a value", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.json_json_formatter_003.CurrentValue;
        }

        if (message.Contains("Read too much", StringComparison.OrdinalIgnoreCase)
            || message.Contains("end of string", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.json_json_formatter_002.CurrentValue;
        }

        return Strings.json_json_formatter_001.CurrentValue;
    }

    private static MappedPosition MapPosition(string text, long lineZero, long bytePositionZero)
    {
        var line = 0L;
        var lineStart = 0;
        var cursor = 0;
        while (line < lineZero && cursor < text.Length)
        {
            var c = text[cursor];
            if (c == '\r')
            {
                cursor += cursor + 1 < text.Length && text[cursor + 1] == '\n' ? 2 : 1;
                line++;
                lineStart = cursor;
            }
            else if (c == '\n')
            {
                cursor++;
                line++;
                lineStart = cursor;
            }
            else
            {
                cursor++;
            }
        }

        if (line < lineZero)
        {
            var eofLine = (int)Math.Min(lineZero + 1, int.MaxValue);
            return new MappedPosition(text.Length, eofLine, 1, IsAtEnd: true);
        }

        var lineEnd = lineStart;
        while (lineEnd < text.Length && text[lineEnd] is not ('\r' or '\n'))
        {
            lineEnd++;
        }

        var targetBytes = bytePositionZero <= 0
            ? 0
            : bytePositionZero > int.MaxValue ? int.MaxValue : (int)bytePositionZero;
        var consumedBytes = 0;
        var utf16Units = 0;
        var index = lineStart;

        while (index < lineEnd)
        {
            var c = text[index];
            int charLength;
            int byteLength;
            if (char.IsHighSurrogate(c) && index + 1 < lineEnd && char.IsLowSurrogate(text[index + 1]))
            {
                charLength = 2;
                byteLength = 4;
            }
            else
            {
                charLength = 1;
                byteLength = c <= 0x7F ? 1 : c <= 0x7FF ? 2 : 3;
            }

            if (consumedBytes + byteLength > targetBytes)
            {
                break;
            }

            consumedBytes += byteLength;
            utf16Units += charLength;
            index += charLength;
            if (consumedBytes >= targetBytes)
            {
                break;
            }
        }

        var offset = Math.Min(lineStart + utf16Units, lineEnd);
        return new MappedPosition(
            offset,
            (int)Math.Min(lineZero + 1, int.MaxValue),
            utf16Units + 1,
            IsAtEnd: offset >= text.Length);
    }

    private readonly record struct ScannedOutput(string Text, int Utf8Bytes);

    private readonly record struct MappedPosition(int Offset, int Line, int Column, bool IsAtEnd);

    private sealed class UnpairedSurrogateException(int offset) : Exception
    {
        public int Offset { get; } = offset;
    }

    private sealed class OutputTooLargeException : Exception
    {
    }
}
