using Screenshot.Localization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Screenshot.Translation;

/// <summary>翻译接口请求失败（业务或协议错误），消息会展示给用户。</summary>
internal sealed class TranslationProviderException(string message) : Exception(message);

/// <summary>翻译输入、接口选择或超时错误。</summary>
internal sealed class TranslationException(string message) : Exception(message);

/// <summary>单条免密钥线路的协议适配器基类。</summary>
internal abstract class TranslationProvider(HttpClient http)
{
    protected HttpClient Http { get; } = http;

    public abstract string Id { get; }

    public abstract string Name { get; }
    public override string ToString() => Name;

    /// <summary>默认顺序，越小越先尝试。</summary>
    public abstract int Order { get; }

    /// <summary>单次请求的字符预算。</summary>
    public virtual int MaxChars => 1000;
    protected virtual int MaxSegments => 1;

    /// <summary>
    /// 是否支持该语言方向。<paramref name="from"/> 是用户选择的源语言（可能是 auto），
    /// <paramref name="effectiveFrom"/> 是本地识别后的具体语言，用于只接受显式源语言的线路。
    /// </summary>
    public virtual bool Supports(string from, string effectiveFrom, string to) => true;

    /// <summary>翻译一个已在预算内的片段；<paramref name="from"/> 可保留 auto 供支持自动检测的接口使用。</summary>
    public abstract Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken);

    public Task<string> TranslateChunkedAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
        => TextChunker.TranslateAsync(
            text,
            MaxChars,
            MaxSegments,
            async (chunks, token) =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                return await TranslateBatchAsync(chunks, from, effectiveFrom, to, timeout.Token).ConfigureAwait(false);
            },
            cancellationToken);

    protected virtual async Task<string[]> TranslateBatchAsync(
        IReadOnlyList<string> chunks, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var results = new string[chunks.Count];
        for (var i = 0; i < chunks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results[i] = await TranslateAsync(chunks[i], from, effectiveFrom, to, cancellationToken).ConfigureAwait(false);
        }
        return results;
    }
}

/// <summary>HTTP 与 JSON 小工具。</summary>
internal static class HttpHelpers
{
    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 4,
        };

        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        return client;
    }

    public static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    public static FormUrlEncodedContent FormContent(IEnumerable<KeyValuePair<string, string>> fields)
        => new(fields);

    public static async Task<string> ReadTextAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                // 错误页可能包含原文，不要把响应正文写进状态栏或日志。
                throw new TranslationProviderException($"HTTP {(int)response.StatusCode} ({response.StatusCode})");
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await ReadTextAsync(response, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new TranslationProviderException(Strings.translation_provider_response_not_valid_json.CurrentValue);
        }
    }

    public static string? String(JsonElement element, params string[] path)
    {
        var current = element;
        foreach (var segment in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
            {
                return null;
            }
        }

        return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
    }

    public static JsonElement? Element(JsonElement element, params string[] path)
    {
        var current = element;
        foreach (var segment in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
            {
                return null;
            }
        }

        return current;
    }

    public static string RequireText(string? value, string providerName)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            throw new TranslationProviderException(string.Format(Strings.translation_provider_returned_empty_translation.CurrentValue, providerName));
        }

        return text;
    }

    public static string DecodeHtml(string text)
    {
        if (!text.Contains('&'))
        {
            return text;
        }

        return System.Text.RegularExpressions.Regex.Replace(
            text,
            "&(#x[0-9a-fA-F]+|#[0-9]+|amp|lt|gt|quot|apos|nbsp|#39);",
            match =>
            {
                var code = match.Groups[1].Value;
                return code switch
                {
                    "amp" => "&",
                    "lt" => "<",
                    "gt" => ">",
                    "quot" => "\"",
                    "apos" or "#39" => "'",
                    "nbsp" => "\u00a0",
                    _ when code.StartsWith("#x", StringComparison.OrdinalIgnoreCase) =>
                        int.TryParse(code[2..], System.Globalization.NumberStyles.HexNumber, null, out var hex)
                            && Rune.IsValid(hex) ? char.ConvertFromUtf32(hex) : match.Value,
                    _ when code.StartsWith('#') =>
                        int.TryParse(code[1..], out var dec) && Rune.IsValid(dec)
                            ? char.ConvertFromUtf32(dec) : match.Value,
                    _ => match.Value,
                };
            });
    }

    public static string EscapeHtml(string text)
    {
        if (!text.Any(static c => c is '&' or '<' or '>' or '"' or '\''))
        {
            return text;
        }

        return text
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&#39;", StringComparison.Ordinal);
    }

    public static string Md5Hex(string input)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }
}
