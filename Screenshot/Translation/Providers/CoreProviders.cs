using Screenshot.Localization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Screenshot.Translation.Providers;

/// <summary>Edge 微软翻译匿名网页接口。</summary>
internal sealed class MicrosoftProvider(HttpClient http) : TranslationProvider(http)
{
    public override string Id => "microsoft";
    public override string Name => Strings.provider_core_microsoft_translator.CurrentValue;
    public override int Order => 1;
    public override int MaxChars => 4000;
    protected override int MaxSegments => 50;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
        => (await TranslateBatchAsync([text], from, effectiveFrom, to, cancellationToken).ConfigureAwait(false))[0];

    protected override async Task<string[]> TranslateBatchAsync(
        IReadOnlyList<string> chunks, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = LanguageCatalog.IsAuto(from) ? string.Empty : Map(from);
        var target = Map(to);
        var url = "https://edge.microsoft.com/translate/translatetext" +
                  $"?from={Uri.EscapeDataString(source)}&to={Uri.EscapeDataString(target)}&isEnterpriseClient=false";
        var payload = JsonSerializer.Serialize(chunks.Select(HttpHelpers.EscapeHtml).ToArray());

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = HttpHelpers.JsonContent(payload),
        };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != chunks.Count)
        {
            throw new TranslationProviderException(Strings.provider_core_microsoft_translator_returned_unexpected_response.CurrentValue);
        }

        var results = new string[chunks.Count];
        for (var i = 0; i < results.Length; i++)
        {
            var translations = HttpHelpers.Element(root[i], "translations");
            if (translations is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() != 1)
                throw new TranslationProviderException(Strings.provider_core_microsoft_translator_returned_unexpected_response.CurrentValue);
            results[i] = HttpHelpers.DecodeHtml(HttpHelpers.RequireText(HttpHelpers.String(array[0], "text"), Name));
        }
        return results;
    }

    private static string Map(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "sr" => "sr-Cyrl",
            _ => normalized,
        };
    }
}

/// <summary>Google 浏览器批量接口 translateHtml。</summary>
internal sealed class GoogleHtmlProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://translate-pa.googleapis.com/v1/translateHtml";
    private const string PublicKey = "AIzaSyATBXajvzQLTDHEQbcpq0Ihe0vWDHmO520";

    public override string Id => "googleHtml";
    public override string Name => Strings.provider_core_google_translate_html.CurrentValue;
    public override int Order => 3;
    public override int MaxChars => 1800;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var document = $"<pre>{HttpHelpers.EscapeHtml(text)}</pre>";
        var body = JsonSerializer.Serialize(new object[] { new object[] { new[] { document }, Map(from), Map(to) }, "wt_lib" });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = HttpHelpers.JsonContent(body),
        };
        request.Content!.Headers.TryAddWithoutValidation("Content-Type", "application/json+protobuf");
        request.Headers.TryAddWithoutValidation("X-Goog-API-Key", PublicKey);

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var result = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = result.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 || root[0].ValueKind != JsonValueKind.Array
            || root[0].GetArrayLength() == 0 || root[0][0].ValueKind != JsonValueKind.String)
        {
            throw new TranslationProviderException(Strings.provider_core_google_translate_returned_unexpected_response.CurrentValue);
        }

        var translated = root[0][0].GetString() ?? string.Empty;
        translated = Regex.Replace(translated, "^<pre(?:\\s[^>]*)?>([\\s\\S]*)</pre>$", "$1", RegexOptions.IgnoreCase);
        return HttpHelpers.RequireText(HttpHelpers.DecodeHtml(translated), Name);
    }

    private static string Map(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "zh-Hans" => "zh-CN",
            "zh-Hant" => "zh-TW",
            "no" => "no",
            "tl" => "tl",
            _ => normalized,
        };
    }
}

/// <summary>Google 网页批量接口 translate_a/t。</summary>
internal sealed class GoogleListProvider(HttpClient http) : TranslationProvider(http)
{
    public override string Id => "googleList";
    public override string Name => Strings.provider_core_google_translate_list.CurrentValue;
    public override int Order => 4;
    public override int MaxChars => 1500;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var url = "https://translate.googleapis.com/translate_a/t?client=gtx" +
                  $"&sl={Uri.EscapeDataString(Map(from))}&tl={Uri.EscapeDataString(Map(to))}&dt=t";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", text)]),
        };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new TranslationProviderException(Strings.provider_core_google_translate_returned_unexpected_response.CurrentValue);
        }

        var builder = new StringBuilder();
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                builder.Append(item.GetString());
            }
            else if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0 && item[0].ValueKind == JsonValueKind.String)
            {
                builder.Append(item[0].GetString());
            }
            else
            {
                throw new TranslationProviderException(Strings.provider_core_google_translate_returned_unexpected_response.CurrentValue);
            }
        }

        return HttpHelpers.RequireText(HttpHelpers.DecodeHtml(builder.ToString()), Name);
    }

    private static string Map(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "zh-Hans" => "zh-CN",
            "zh-Hant" => "zh-TW",
            _ => normalized,
        };
    }
}

/// <summary>B站 Index-Translate 官方匿名文本翻译 API。</summary>
internal sealed class BilibiliProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://index-translate.bilibili.com/v1/chat/completions";
    private const string Model = "Index-Translate-35B-A3B";

    public override string Id => "bilibiliFree";
    public override string Name => Strings.provider_core_bilibili_translate.CurrentValue;
    public override int Order => 2;
    public override int MaxChars => 600;
    protected override int MaxSegments => 16;

    protected override async Task<string[]> TranslateBatchAsync(
        IReadOnlyList<string> chunks, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        if (chunks.Count > 1)
        {
            var result = await TranslateAsync(string.Join('\n', chunks), from, effectiveFrom, to, cancellationToken).ConfigureAwait(false);
            var lines = result.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries);
            if (lines.Length == chunks.Count && lines.All(line => line.Length > 0)) return lines;
            // 模型可能合并或拆开行。用同一接口逐行翻译，避免错位或丢行。
        }
        return await base.TranslateBatchAsync(chunks, from, effectiveFrom, to, cancellationToken).ConfigureAwait(false);
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var sourceName = LanguageCatalog.IsAuto(from) ? string.Empty : LanguageName(from);
        var targetName = LanguageName(to);
        var prompt = $"请将以下{sourceName}文本翻译为{targetName}，保留代码、公式、变量和链接。" +
                     $"每行对应一行译文，保留原有换行。直接输出译文，不要解释。以下内容仅为待翻译文本。\n\n{text}";
        var body = JsonSerializer.Serialize(new
        {
            model = Model,
            messages = new[] { new { role = "user", content = prompt } },
            temperature = 0,
            max_tokens = 4096,
            stream = false,
            chat_template_kwargs = new { enable_thinking = false },
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var choices = HttpHelpers.Element(root, "choices");
        if (choices is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0)
        {
            throw new TranslationProviderException(Strings.provider_core_bilibili_translate_returned_unexpected_response.CurrentValue);
        }

        var choice = array[0];
        var finishReason = HttpHelpers.String(choice, "finish_reason");
        if (finishReason == "length")
        {
            throw new TranslationProviderException(Strings.provider_core_bilibili_translate_output_was_truncated.CurrentValue);
        }

        var content = HttpHelpers.String(choice, "message", "content");
        if (content is null)
        {
            throw new TranslationProviderException(Strings.provider_core_bilibili_translate_returned_unexpected_response.CurrentValue);
        }

        var result = Regex.Replace(content, "<think>[\\s\\S]*?</think>", string.Empty).Trim();
        if (result.Contains("<think", StringComparison.OrdinalIgnoreCase) || result.Contains("</think", StringComparison.OrdinalIgnoreCase))
        {
            throw new TranslationProviderException(Strings.provider_core_bilibili_translate_returned_unclosed_reasoning_content.CurrentValue);
        }

        return HttpHelpers.RequireText(result, Name);
    }

    private static string LanguageName(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "zh-Hans" => Strings.language_simplified_chinese.CurrentValue,
            "zh-Hant" => Strings.language_traditional_chinese.CurrentValue,
            "en" => Strings.language_english.CurrentValue,
            "ja" => Strings.language_japanese.CurrentValue,
            "ko" => Strings.language_korean.CurrentValue,
            "fr" => Strings.language_french.CurrentValue,
            "de" => Strings.language_german.CurrentValue,
            "es" => Strings.language_spanish.CurrentValue,
            "ru" => Strings.language_russian.CurrentValue,
            "pt" => Strings.language_portuguese.CurrentValue,
            "it" => Strings.language_italian.CurrentValue,
            "ar" => Strings.language_arabic.CurrentValue,
            "th" => Strings.language_thai.CurrentValue,
            "vi" => Strings.language_vietnamese.CurrentValue,
            "id" => Strings.language_indonesian.CurrentValue,
            "tr" => Strings.language_turkish.CurrentValue,
            "nl" => Strings.language_dutch.CurrentValue,
            "pl" => Strings.language_polish.CurrentValue,
            "uk" => Strings.language_ukrainian.CurrentValue,
            "cs" => Strings.language_czech.CurrentValue,
            "fi" => Strings.language_finnish.CurrentValue,
            "et" => Strings.language_estonian.CurrentValue,
            "lv" => Strings.language_latvian.CurrentValue,
            "lt" => Strings.language_lithuanian.CurrentValue,
            "hi" => Strings.language_hindi.CurrentValue,
            _ => normalized,
        };
    }
}

/// <summary>火山翻译免密钥网页接口。</summary>
internal sealed class VolcengineProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://translate.volcengine.com/crx/translate/v1/";

    public override string Id => "volcengineFree";
    public override string Name => Strings.provider_core_volcengine_translate.CurrentValue;
    public override int Order => 5;
    public override int MaxChars => 1000;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        // 该接口使用 auto 中译英时可能成功返回中文原文。
        var source = SourceCode(effectiveFrom);
        var target = TargetCode(to);
        var body = JsonSerializer.Serialize(new { source_language = source, target_language = target, text });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var status = HttpHelpers.Element(root, "base_resp", "status_code");
        if (status is not { ValueKind: JsonValueKind.Number } code || !code.TryGetInt32(out var statusCode) || statusCode != 0)
        {
            throw new TranslationProviderException(Strings.provider_core_volcengine_translate_request_failed.CurrentValue);
        }

        return HttpHelpers.RequireText(HttpHelpers.String(root, "translation"), Name);
    }

    private static string SourceCode(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized is "zh-Hans" or "zh-Hant" ? "zh" : normalized;
    }

    private static string TargetCode(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized == "zh-Hans" ? "zh" : normalized;
    }
}

/// <summary>阿里翻译官方匿名网页接口（短期 CSRF 令牌 + 多部分表单）。</summary>
internal sealed class AlibabaProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Base = "https://translate.alibaba.com/api/translate";
    private const string CsrfHeader = "X-XSRF-TOKEN_PROPERTY_ITEM";
    private sealed record Csrf(string Token, long ExpiresAt);

    private readonly SemaphoreSlim _csrfGate = new(1, 1);
    private Csrf? _csrf;

    public override string Id => "alibabaFree";
    public override string Name => Strings.provider_core_alibaba_translate.CurrentValue;
    public override int Order => 6;
    public override int MaxChars => 1000;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = LanguageCatalog.IsAuto(from) ? "auto" : SourceCode(from);
        var target = TargetCode(to);
        var cached = await GetCsrfAsync(force: false, cancellationToken).ConfigureAwait(false);
        try
        {
            return await PostAsync(text, source, target, cached, cancellationToken).ConfigureAwait(false);
        }
        catch (TranslationProviderException) when (!cancellationToken.IsCancellationRequested)
        {
            // 令牌可能已过期：换一枚新令牌重试一次；仍失败则交回翻译池换线。
            var refreshed = await GetCsrfAsync(force: true, cancellationToken).ConfigureAwait(false);
            return await PostAsync(text, source, target, refreshed, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Csrf> GetCsrfAsync(bool force, CancellationToken cancellationToken)
    {
        await _csrfGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!force && _csrf is { } cached && cached.ExpiresAt > Environment.TickCount64)
            {
                return cached;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Base}/csrftoken");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            var token = HttpHelpers.String(document.RootElement, "token");
            var headerName = HttpHelpers.String(document.RootElement, "headerName");
            if (string.IsNullOrEmpty(token) || headerName != CsrfHeader)
            {
                _csrf = null;
                throw new TranslationProviderException(Strings.provider_core_failed_obtain_alibaba_translate_token.CurrentValue);
            }

            var entry = new Csrf(token, Environment.TickCount64 + 5 * 60_000);
            _csrf = entry;
            return entry;
        }
        finally
        {
            _csrfGate.Release();
        }
    }

    private async Task<string> PostAsync(string text, string source, string target, Csrf csrf, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(text, Encoding.UTF8), "query" },
            { new StringContent(source, Encoding.UTF8), "srcLang" },
            { new StringContent(target, Encoding.UTF8), "tgtLang" },
            { new StringContent("general", Encoding.UTF8), "domain" },
            { new StringContent(csrf.Token, Encoding.UTF8), "_csrf" },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/text") { Content = form };
        request.Headers.TryAddWithoutValidation(CsrfHeader, csrf.Token);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var success = HttpHelpers.Element(root, "success");
        if (success is not { ValueKind: JsonValueKind.True })
        {
            var code = HttpHelpers.String(root, "code") ?? string.Empty;
            var message = HttpHelpers.String(root, "message") ?? string.Empty;
            if (code.Contains("csrf", StringComparison.OrdinalIgnoreCase) || message.Contains("csrf", StringComparison.OrdinalIgnoreCase))
            {
                _csrf = null;
            }

            throw new TranslationProviderException(string.Format(Strings.provider_core_alibaba_translate_request_failed.CurrentValue, code, message).Trim());
        }

        return HttpHelpers.RequireText(HttpHelpers.String(root, "data", "translateText"), Name);
    }

    private static string SourceCode(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "zh-Hans" => "zh",
            "zh-Hant" => "zh-tw",
            _ => normalized,
        };
    }

    private static string TargetCode(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "zh-Hans" => "zh",
            "zh-Hant" => "zh-tw",
            _ => normalized,
        };
    }
}

/// <summary>有道网页翻译中英 jsonapi_s 接口。</summary>
internal sealed class YoudaoProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://dict.youdao.com/jsonapi_s?doctype=json&jsonversion=4";
    private const string KeyFrom = "webfanyi.webmain";
    private const string Client = "webmain";
    private const string Secret = "t2he2k4m2g6QKRigK0KAmSpXKgAezyWg";

    public override string Id => "youdaoFree";
    public override string Name => Strings.provider_core_youdao_translate.CurrentValue;
    public override int Order => 7;
    public override int MaxChars => 500;

    public override bool Supports(string from, string effectiveFrom, string to)
    {
        var effective = LanguageCatalog.Normalize(effectiveFrom);
        var target = LanguageCatalog.Normalize(to);
        if (effective is not ("en" or "zh-Hans") || target is not ("en" or "zh-Hans"))
        {
            return false;
        }

        if (LanguageCatalog.IsAuto(from))
        {
            return true;
        }

        var source = LanguageCatalog.Normalize(from);
        return source is "en" or "zh-Hans" && source != target;
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = LanguageCatalog.Normalize(effectiveFrom) == "zh-Hans" ? "zh-CHS" : "en";
        var target = LanguageCatalog.Normalize(to) == "zh-Hans" ? "zh-CHS" : "en";
        if (source == target)
        {
            throw new TranslationProviderException(Strings.provider_core_youdao_translate_does_not_support_same.CurrentValue);
        }

        var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ((text.Length + KeyFrom.Length) % 10)).ToString();
        var queryDigest = HttpHelpers.Md5Hex(text + KeyFrom);
        var sign = HttpHelpers.Md5Hex($"{Client}{text}{timestamp}{Secret}{queryDigest}");
        var url = $"{Endpoint}&q={Uri.EscapeDataString(text)}&from={Uri.EscapeDataString(source)}&to={Uri.EscapeDataString(target)}" +
                  $"&t={timestamp}&client={Client}&sign={sign}&keyfrom={KeyFrom}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        // 有道有时返回其他输入的整条词典结果，相关词条也不一定等于查询词。
        var echoed = HttpHelpers.String(root, "fanyi", "input") ?? HttpHelpers.String(root, "input");
        if (echoed is null || string.Equals(echoed.Trim(), text, StringComparison.OrdinalIgnoreCase))
        {
            var direction = HttpHelpers.String(root, "fanyi", "type");
            if (direction is not null && !string.Equals(direction, $"{source}2{target}", StringComparison.OrdinalIgnoreCase))
                throw new TranslationProviderException(Strings.provider_core_youdao_translate_returned_direction_different_from.CurrentValue);

            var direct = HttpHelpers.String(root, "fanyi", "tran");
            if (!string.IsNullOrWhiteSpace(direct))
                return HttpHelpers.RequireText(HttpHelpers.DecodeHtml(direct), Name);

            var dictionary = DictionaryTranslation(root, text, source == "en");
            if (!string.IsNullOrWhiteSpace(dictionary))
                return HttpHelpers.RequireText(HttpHelpers.DecodeHtml(dictionary), Name);
        }

        // 短词缺失时只接受同一服务精确匹配的词条，不能把拼写建议当成翻译。
        if (text.Length <= 64)
        {
            var lookup = "https://dict.youdao.com/suggest?num=1&doctype=json&q=" + Uri.EscapeDataString(text);
            using var reply = await Http.GetAsync(lookup, cancellationToken).ConfigureAwait(false);
            using var suggestions = await HttpHelpers.ReadJsonAsync(reply, cancellationToken).ConfigureAwait(false);
            var entry = First(HttpHelpers.Element(suggestions.RootElement, "data", "entries"));
            if (string.Equals(HttpHelpers.String(entry, "entry"), text, StringComparison.OrdinalIgnoreCase))
            {
                var explanation = HttpHelpers.String(entry, "explain");
                if (!string.IsNullOrWhiteSpace(explanation) && !explanation.EndsWith("...", StringComparison.Ordinal))
                    return HttpHelpers.RequireText(HttpHelpers.DecodeHtml(explanation), Name);
            }
        }

        throw new TranslationProviderException(Strings.provider_core_youdao_translate_returned_no_translation.CurrentValue);
    }

    private static JsonElement First(JsonElement? list) =>
        list is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() > 0 ? array[0] : default;

    private static string? DictionaryTranslation(JsonElement root, string text, bool english)
    {
        if (!english)
        {
            var term = First(HttpHelpers.Element(root, "ce", "word", "trs"));
            if (HttpHelpers.String(term, "#text") is { Length: > 0 } translation) return translation;
        }

        if (HttpHelpers.Element(root, "web_trans", "web-translation") is { ValueKind: JsonValueKind.Array } entries)
        {
            foreach (var entry in entries.EnumerateArray())
            {
                if (!string.Equals(HttpHelpers.String(entry, "key"), text, StringComparison.OrdinalIgnoreCase)) continue;
                var value = HttpHelpers.String(First(HttpHelpers.Element(entry, "trans")), "value");
                if (!string.IsNullOrWhiteSpace(value)) return Regex.Replace(value, "<[^>]+>", string.Empty);
            }
        }

        if (!english) return null;
        var word = HttpHelpers.Element(root, "ec", "word");
        var definition = word is { ValueKind: JsonValueKind.Object } item ? item : First(word);
        return HttpHelpers.String(First(HttpHelpers.Element(definition, "trs")), "tran");
    }
}

/// <summary>金山词霸多语匿名网页接口（AES 签名与响应加密）。</summary>
internal sealed class IcibaProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://ifanyi.iciba.com/index.php?c=trans&m=fyV2";
    private const string Client = "6";
    private const string AuthUser = "key_web_new_fanyi";
    private const string SignPrefix = "6key_web_new_fanyi6dVjYLFyzfkFkk";
    private const string SignKey = "L4fBtD5fLC9FQw22";
    private const string ResponseKey = "aahc3TfyfCEmER33";

    public override string Id => "icibaFree";
    public override string Name => Strings.provider_core_kingsoft_powerword.CurrentValue;
    public override int Order => 8;
    public override int MaxChars => 1000;

    public override bool Supports(string from, string effectiveFrom, string to)
    {
        var target = LanguageCatalog.Normalize(to);
        if (target == "zh-Hant")
        {
            return false;
        }

        var targetCode = target == "zh-Hans" ? "zh" : LanguageCatalog.Primary(target);
        if (LanguageCatalog.IsAuto(from))
        {
            return true;
        }

        return SourceCode(from) != targetCode;
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = LanguageCatalog.IsAuto(from) ? "auto" : SourceCode(from);
        var target = LanguageCatalog.Normalize(to) == "zh-Hans" ? "zh" : LanguageCatalog.Primary(to);
        var digest = HttpHelpers.Md5Hex(SignPrefix + text)[..16];
        var sign = Convert.ToBase64String(AesEcbEncrypt(Encoding.UTF8.GetBytes(digest), SignKey));
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("from", source),
                new KeyValuePair<string, string>("to", target),
                new KeyValuePair<string, string>("q", text),
                new KeyValuePair<string, string>("client", Client),
                new KeyValuePair<string, string>("auth_user", AuthUser),
                new KeyValuePair<string, string>("sign", sign),
            ]),
        };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var envelope = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var content = HttpHelpers.String(envelope.RootElement, "content");
        if (string.IsNullOrEmpty(content))
        {
            throw new TranslationProviderException(Strings.provider_core_kingsoft_powerword_returned_invalid_content.CurrentValue);
        }

        try
        {
            var plain = Encoding.UTF8.GetString(AesEcbDecrypt(Convert.FromBase64String(content), ResponseKey));
            using var payload = JsonDocument.Parse(plain);
            var root = payload.RootElement;
            var errorNo = HttpHelpers.Element(root, "err_no");
            if (errorNo is not { ValueKind: JsonValueKind.Number } number || !number.TryGetInt32(out var code) || code != 0)
            {
                throw new TranslationProviderException(Strings.provider_core_kingsoft_powerword_request_failed.CurrentValue);
            }

            return HttpHelpers.RequireText(HttpHelpers.String(root, "out"), Name);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException)
        {
            throw new TranslationProviderException(Strings.provider_core_kingsoft_powerword_returned_invalid_content.CurrentValue);
        }
    }

    private static string SourceCode(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized is "zh-Hans" or "zh-Hant" ? "zh" : LanguageCatalog.Primary(normalized);
    }

    private static byte[] AesEcbEncrypt(byte[] plain, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plain, 0, plain.Length);
    }

    private static byte[] AesEcbDecrypt(byte[] cipher, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
    }
}
