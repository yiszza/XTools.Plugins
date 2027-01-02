using Screenshot.Localization;
using System.Text;
using System.Text.Json;

namespace Screenshot.Translation.Providers;

/// <summary>Lara 官方匿名网页接口。</summary>
internal sealed class LaraProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://webapi.laratranslate.com/translate/segmented";

    public override string Id => "laraFree";
    public override string Name => "Lara";
    public override int Order => 9;
    public override int MaxChars => 1000;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            q = text,
            source = Map(from),
            target = Map(to),
            source_hint = string.Empty,
            style = "faithful",
            content_type = "text/plain",
            adapt_to = Array.Empty<string>(),
            glossaries = Array.Empty<string>(),
            instructions = Array.Empty<string>(),
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        request.Headers.TryAddWithoutValidation("X-Lara-Client", "Webapp");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var status = HttpHelpers.Element(root, "status");
        if (status is not { ValueKind: JsonValueKind.Number } number || !number.TryGetInt32(out var code) || code != 200)
        {
            throw new TranslationProviderException(Strings.provider_community_lara_request_failed.CurrentValue);
        }

        var translations = HttpHelpers.Element(root, "content", "translations");
        if (translations is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0)
        {
            throw new TranslationProviderException(Strings.provider_community_lara_returned_unexpected_response.CurrentValue);
        }

        var builder = new StringBuilder();
        foreach (var item in array.EnumerateArray())
        {
            var translation = HttpHelpers.String(item, "translation");
            if (string.IsNullOrWhiteSpace(translation))
            {
                throw new TranslationProviderException(Strings.provider_community_lara_returned_empty_translation.CurrentValue);
            }

            builder.Append(translation);
        }

        return HttpHelpers.RequireText(builder.ToString(), Name);
    }

    private static string Map(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "auto" => string.Empty,
            "zh-Hans" => "zh-CN",
            "zh-Hant" => "zh-TW",
            _ => normalized,
        };
    }
}

/// <summary>360 翻译免密钥网页接口（仅中英互译）。</summary>
internal sealed class So360Provider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://fanyi.so.com/index/search";

    public override string Id => "so360Free";
    public override string Name => Strings.provider_community_360_translate.CurrentValue;
    public override int Order => 10;
    public override int MaxChars => 1000;

    public override bool Supports(string from, string effectiveFrom, string to)
    {
        var effective = LanguageCatalog.Normalize(effectiveFrom);
        var target = LanguageCatalog.Normalize(to);
        if (effective is not ("en" or "zh-Hans") || target is not ("en" or "zh-Hans"))
        {
            return false;
        }

        return effective != target;
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = LanguageCatalog.Normalize(effectiveFrom);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("eng", source == "en" ? "1" : "0"),
                new KeyValuePair<string, string>("validate", string.Empty),
                new KeyValuePair<string, string>("ignore_trans", "0"),
                new KeyValuePair<string, string>("query", text),
            ]),
        };
        request.Headers.TryAddWithoutValidation("pro", "fanyi");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var error = HttpHelpers.Element(root, "error");
        if (error is not { ValueKind: JsonValueKind.Number } number || !number.TryGetInt32(out var code) || code != 0)
        {
            throw new TranslationProviderException(Strings.provider_community_360_translate_request_failed.CurrentValue);
        }

        return HttpHelpers.RequireText(HttpHelpers.String(root, "data", "fanyi"), Name);
    }
}

/// <summary>iTranslate 官方匿名网页接口。</summary>
internal sealed class ITranslateProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://web-api.itranslateapp.com/v3/texts/translate";

    public override string Id => "itranslateFree";
    public override string Name => "iTranslate";
    public override int Order => 11;
    public override int MaxChars => 1000;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            source = new { dialect = Map(from), text },
            target = new { dialect = Map(to) },
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        return HttpHelpers.RequireText(HttpHelpers.String(document.RootElement, "target", "text"), Name);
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

/// <summary>Translate.com 官方匿名网页接口。</summary>
internal sealed class TranslateComProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://www.translate.com/translator/ajax_translate";

    public override string Id => "translateComFree";
    public override string Name => "Translate.com";
    public override int Order => 12;
    public override int MaxChars => 1000;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("text_to_translate", text),
                new KeyValuePair<string, string>("source_lang", Map(effectiveFrom)),
                new KeyValuePair<string, string>("translated_lang", Map(to)),
                new KeyValuePair<string, string>("use_cache_only", "false"),
            ]),
        };
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (HttpHelpers.String(root, "result") != "success")
        {
            throw new TranslationProviderException(Strings.provider_community_translate_com_request_failed.CurrentValue);
        }

        return HttpHelpers.RequireText(HttpHelpers.String(root, "translated_text"), Name);
    }

    private static string Map(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "zh-Hans" => "zh",
            "zh-Hant" => "zh-TW",
            _ => LanguageCatalog.Primary(normalized),
        };
    }
}

/// <summary>PONS 官方匿名网页接口。</summary>
internal sealed class PonsProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://api.pons.com/text-translation-web/v4/translate?locale=en";

    public override string Id => "ponsFree";
    public override string Name => "PONS";
    public override int Order => 13;
    public override int MaxChars => 1000;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["impressionId"] = Guid.NewGuid().ToString(),
            ["targetLanguage"] = Map(to),
            ["text"] = text,
        };
        if (!LanguageCatalog.IsAuto(from))
        {
            payload["sourceLanguage"] = Map(from);
        }

        var body = JsonSerializer.Serialize(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        return HttpHelpers.RequireText(HttpHelpers.String(document.RootElement, "text"), Name);
    }

    private static string Map(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        return normalized switch
        {
            "zh-Hans" => "zh-cn",
            "zh-Hant" => "zh-tw",
            _ => LanguageCatalog.Primary(normalized),
        };
    }
}

/// <summary>Wikimedia MinT 开放神经翻译。</summary>
internal sealed class WikimediaMintProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://translate.wmcloud.org/api/translate";

    public override string Id => "wikimediaMintFree";
    public override string Name => "Wikimedia MinT";
    public override int Order => 14;
    public override int MaxChars => 1000;

    public override bool Supports(string from, string effectiveFrom, string to)
    {
        if (LanguageCatalog.Normalize(to) == "zh-Hant")
        {
            return false;
        }

        return LanguageCatalog.Primary(effectiveFrom) != LanguageCatalog.Primary(to);
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            content = text,
            source_language = LanguageCatalog.Primary(effectiveFrom),
            target_language = LanguageCatalog.Primary(to),
            format = "text",
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        return HttpHelpers.RequireText(HttpHelpers.String(document.RootElement, "translation"), Name);
    }
}

/// <summary>讯飞听见免密钥网页接口（简体中文与其他语种互译）。</summary>
internal sealed class IflyrecProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://www.iflyrec.com/TranslationService/v1/textTranslation";

    private static readonly Dictionary<string, string> Languages = new(StringComparer.Ordinal)
    {
        ["zh-Hans"] = "1",
        ["en"] = "2",
        ["ja"] = "3",
        ["ko"] = "4",
        ["ru"] = "5",
        ["fr"] = "6",
        ["es"] = "7",
        ["vi"] = "8",
        ["ar"] = "12",
        ["de"] = "13",
        ["it"] = "14",
    };

    public override string Id => "iflyrecFree";
    public override string Name => Strings.provider_community_iflytek_hearing.CurrentValue;
    public override int Order => 15;
    public override int MaxChars => 1000;

    public override bool Supports(string from, string effectiveFrom, string to)
    {
        if (LanguageCatalog.Normalize(to) == "zh-Hant")
        {
            return false;
        }

        var source = MapCode(effectiveFrom);
        var target = MapCode(to);
        if (source is null || target is null || source == target)
        {
            return false;
        }

        return source == "1" || target == "1";
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = MapCode(effectiveFrom) ?? throw new TranslationProviderException(Strings.provider_community_iflytek_hearing_does_not_support_source.CurrentValue);
        var target = MapCode(to) ?? throw new TranslationProviderException(Strings.provider_community_iflytek_hearing_does_not_support_target.CurrentValue);
        var body = JsonSerializer.Serialize(new
        {
            from = source,
            to = target,
            contents = new[] { new { text, frontBlankLine = 0 } },
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (HttpHelpers.String(root, "code") != "000000")
        {
            throw new TranslationProviderException(Strings.provider_community_iflytek_hearing_request_failed.CurrentValue);
        }

        var biz = HttpHelpers.Element(root, "biz");
        if (biz is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0)
        {
            throw new TranslationProviderException(Strings.provider_community_iflytek_hearing_returned_unexpected_response.CurrentValue);
        }

        return HttpHelpers.RequireText(HttpHelpers.String(array[0], "translateResult"), Name);
    }

    private static string? MapCode(string code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        if (normalized == "zh-Hant")
        {
            normalized = "zh-Hans";
        }

        return Languages.GetValueOrDefault(normalized);
    }
}

/// <summary>Glosbe 官方匿名网页接口。</summary>
internal sealed class GlosbeProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://translator-api.glosbe.com/translateByLang";

    public override string Id => "glosbeFree";
    public override string Name => "Glosbe";
    public override int Order => 16;
    public override int MaxChars => 1000;

    public override bool Supports(string from, string effectiveFrom, string to)
    {
        if (LanguageCatalog.Normalize(to) == "zh-Hant")
        {
            return false;
        }

        return LanguageCatalog.Primary(effectiveFrom) != LanguageCatalog.Primary(to);
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var url = $"{Endpoint}?sourceLang={Uri.EscapeDataString(LanguageCatalog.Primary(effectiveFrom))}" +
                  $"&targetLang={Uri.EscapeDataString(LanguageCatalog.Primary(to))}";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(text, Encoding.UTF8, "text/plain"),
        };
        // 完整浏览器 UA 会触发该端点的 Cloudflare 质询，简洁 UA 可直接匿名访问。
        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        return HttpHelpers.RequireText(HttpHelpers.String(document.RootElement, "translation"), Name);
    }
}

/// <summary>LINDAT CUBBITT 开放神经翻译（欧洲语种互译）。</summary>
internal sealed class LindatProvider(HttpClient http) : TranslationProvider(http)
{
    private const string BaseUrl = "https://lindat.mff.cuni.cz/services/translation/api/v2/models";

    private static readonly HashSet<string> Models = new(StringComparer.Ordinal)
    {
        "en-cs", "cs-en", "en-hi", "en-fr", "fr-en", "en-de", "de-en", "ru-en", "en-ru", "en-pl", "pl-en",
        "uk-cs", "cs-uk", "ru-cs", "cs-ru",
    };

    public override string Id => "lindatFree";
    public override string Name => "LINDAT";
    public override int Order => 17;
    public override int MaxChars => 1000;

    public override bool Supports(string from, string effectiveFrom, string to)
        => Models.Contains(ModelOf(effectiveFrom, to));

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var model = ModelOf(effectiveFrom, to);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/{model}")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("input_text", text)]),
        };
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
        {
            throw new TranslationProviderException(Strings.provider_community_lindat_returned_unexpected_response.CurrentValue);
        }

        var builder = new StringBuilder();
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new TranslationProviderException(Strings.provider_community_lindat_returned_unexpected_response.CurrentValue);
            }

            builder.Append(item.GetString());
        }

        return HttpHelpers.RequireText(builder.ToString(), Name);
    }

    private static string ModelOf(string from, string to)
        => $"{LanguageCatalog.Primary(from)}-{LanguageCatalog.Primary(to)}";
}

/// <summary>TartuNLP 开放神经翻译（欧洲多语）。</summary>
internal sealed class TartuNlpProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://api.tartunlp.ai/translation/v2";

    private static readonly HashSet<string> Languages = new(StringComparer.Ordinal)
    {
        "en", "et", "fi", "de", "lv", "lt", "ru", "uk",
    };

    public override string Id => "tartuNlpFree";
    public override string Name => "TartuNLP";
    public override int Order => 18;
    public override int MaxChars => 1000;

    public override bool Supports(string from, string effectiveFrom, string to)
    {
        var source = LanguageCatalog.Primary(effectiveFrom);
        var target = LanguageCatalog.Primary(to);
        return source != target && Languages.Contains(source) && Languages.Contains(target);
    }

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            text,
            src = LanguageCatalog.Primary(effectiveFrom),
            tgt = LanguageCatalog.Primary(to),
            application = "fluentread",
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        return HttpHelpers.RequireText(HttpHelpers.String(document.RootElement, "result"), Name);
    }
}

/// <summary>Vivaldi Mimir 免密钥翻译接口。</summary>
internal sealed class VivaldiProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://mimir.vivaldi.com/translate";

    public override string Id => "vivaldiFree";
    public override string Name => Strings.provider_community_vivaldi_translate.CurrentValue;
    public override int Order => 19;
    public override int MaxChars => 1000;

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = Map(from, allowEmpty: true);
        var payload = new Dictionary<string, object?>
        {
            ["q"] = text,
            ["target"] = Map(to, allowEmpty: false),
        };
        if (source.Length > 0)
        {
            payload["source"] = source;
        }

        var body = JsonSerializer.Serialize(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = HttpHelpers.JsonContent(body) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        return HttpHelpers.RequireText(HttpHelpers.String(document.RootElement, "translatedText"), Name);
    }

    private static string Map(string code, bool allowEmpty)
    {
        var normalized = LanguageCatalog.Normalize(code);
        if (normalized == "auto")
        {
            return allowEmpty ? string.Empty : "en";
        }

        return normalized is "zh-Hans" or "zh-Hant" ? normalized : LanguageCatalog.Primary(normalized);
    }
}

/// <summary>MyMemory 官方匿名 API（每天有免费字符额度，作为低速后备线路）。</summary>
internal sealed class MyMemoryProvider(HttpClient http) : TranslationProvider(http)
{
    private const string Endpoint = "https://api.mymemory.translated.net/get";

    public override string Id => "myMemory";
    public override string Name => "MyMemory";
    public override int Order => 20;

    // 接口按 UTF-8 字节限制 500 字节；150 字符对中文等三字节文字也留有余量。
    public override int MaxChars => 150;

    public override bool Supports(string from, string effectiveFrom, string to)
        => LanguageCatalog.Primary(effectiveFrom) != LanguageCatalog.Primary(to) || LanguageCatalog.Normalize(effectiveFrom) != LanguageCatalog.Normalize(to);

    public override async Task<string> TranslateAsync(string text, string from, string effectiveFrom, string to, CancellationToken cancellationToken)
    {
        var source = Map(effectiveFrom);
        var target = Map(to);
        var url = $"{Endpoint}?q={Uri.EscapeDataString(text)}&langpair={Uri.EscapeDataString($"{source}|{target}")}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            throw new TranslationProviderException(Strings.provider_community_mymemory_free_quota_exhausted.CurrentValue);
        using var document = await HttpHelpers.ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var quota = HttpHelpers.Element(root, "quotaFinished");
        if (quota is { ValueKind: JsonValueKind.True })
        {
            throw new TranslationProviderException(Strings.provider_community_mymemory_free_quota_exhausted.CurrentValue);
        }

        var status = HttpHelpers.Element(root, "responseStatus");
        var statusText = status.HasValue
            ? status.Value.ValueKind == JsonValueKind.String ? status.Value.GetString() : status.Value.GetRawText()
            : null;
        if (statusText != "200")
        {
            throw new TranslationProviderException(Strings.provider_community_mymemory_request_failed.CurrentValue);
        }

        var translated = HttpHelpers.String(root, "responseData", "translatedText");
        if (translated is not null && translated.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
        {
            throw new TranslationProviderException(Strings.provider_community_mymemory_free_quota_exhausted.CurrentValue);
        }

        return HttpHelpers.RequireText(translated, Name);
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
