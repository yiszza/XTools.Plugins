using Screenshot.Localization;
using System.Diagnostics;
using XTools.Contracts;
using Screenshot.Translation.Providers;

namespace Screenshot.Translation;

/// <summary>一次成功翻译的结果与线路信息。</summary>
internal sealed record TranslationOutcome
{
    public required string Text { get; init; }
    public required string ProviderId { get; init; }
    public required string ProviderName { get; init; }
    public required string SourceLanguage { get; init; }
    public required string TargetLanguage { get; init; }
    public required long ElapsedMs { get; init; }
    public bool Passthrough { get; init; }
}

/// <summary>只向用户选定的已启用接口发送原文。</summary>
internal sealed class TranslationPool : IDisposable
{
    public const int MaxInputLength = 5000;
    private const string EnabledKey = "translation.enabled";
    private readonly HttpClient _http;
    private readonly List<TranslationProvider> _providers;
    private readonly IPluginStorage _storage;

    internal event Action? ProvidersChanged;
    internal IReadOnlyList<TranslationProvider> EnabledProviders { get; private set; }

    public TranslationPool(IPluginStorage storage, HttpMessageHandler? handler = null)
    {
        _storage = storage;
        _http = handler is null ? HttpHelpers.CreateClient() : new HttpClient(handler);
        _providers =
        [
            new MicrosoftProvider(_http),
            new BilibiliProvider(_http),
            new GoogleHtmlProvider(_http),
            new GoogleListProvider(_http),
            new VolcengineProvider(_http),
            new AlibabaProvider(_http),
            new YoudaoProvider(_http),
            new IcibaProvider(_http),
            new LaraProvider(_http),
            new So360Provider(_http),
            new ITranslateProvider(_http),
            new TranslateComProvider(_http),
            new PonsProvider(_http),
            new WikimediaMintProvider(_http),
            new IflyrecProvider(_http),
            new GlosbeProvider(_http),
            new LindatProvider(_http),
            new TartuNlpProvider(_http),
            new VivaldiProvider(_http),
            new MyMemoryProvider(_http),
        ];
        _providers.Sort(static (left, right) => left.Order.CompareTo(right.Order));
        var saved = storage.Get(EnabledKey);
        EnabledProviders = saved is null ? _providers : Resolve(saved.Split(','));
    }

    public int ProviderCount => EnabledProviders.Count;
    internal IReadOnlyList<TranslationProvider> Providers => _providers;

    private TranslationProvider[] Resolve(IEnumerable<string> ids) =>
        ids.Distinct(StringComparer.Ordinal)
           .Select(id => _providers.Find(provider => provider.Id == id))
           .OfType<TranslationProvider>().ToArray();

    internal void SetEnabled(IEnumerable<string> ids)
    {
        var ordered = Resolve(ids);
        if (EnabledProviders.SequenceEqual(ordered)) return;

        _storage.Set(EnabledKey, string.Join(",", ordered.Select(p => p.Id)));
        EnabledProviders = ordered;
        ProvidersChanged?.Invoke();
    }

    public async Task<TranslationOutcome> TranslateAsync(
        string text, string source, string target, TranslationProvider provider, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!EnabledProviders.Contains(provider))
            throw new TranslationException(Strings.translation_selected_provider_disabled_choose_another.CurrentValue);

        text ??= string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new TranslationException(Strings.translation_there_no_text_translate.CurrentValue);
        }

        if (text.Length > MaxInputLength)
        {
            throw new TranslationException(string.Format(Strings.translation_text_too_long_characters_most_characters.CurrentValue, text.Length, MaxInputLength));
        }

        var requestedSource = LanguageCatalog.Normalize(source);
        var effectiveFrom = LanguageCatalog.IsAuto(requestedSource) ? LanguageDetector.Detect(text) : requestedSource;
        var normalizedTarget = LanguageCatalog.Normalize(target);
        if (LanguageCatalog.IsAuto(normalizedTarget))
        {
            normalizedTarget = LanguageCatalog.AutoTarget(effectiveFrom, System.Globalization.CultureInfo.CurrentCulture);
        }

        if (string.Equals(effectiveFrom, normalizedTarget, StringComparison.OrdinalIgnoreCase))
        {
            return new TranslationOutcome
            {
                Text = text.Trim(),
                ProviderId = "passthrough",
                ProviderName = Strings.translation_no_translation_needed.CurrentValue,
                SourceLanguage = effectiveFrom,
                TargetLanguage = normalizedTarget,
                ElapsedMs = 0,
                Passthrough = true,
            };
        }

        if (!provider.Supports(requestedSource, effectiveFrom, normalizedTarget))
            throw new TranslationException(string.Format(Strings.translation_provider_does_not_support_switch_providers.CurrentValue, LanguageCatalog.LabelOf(effectiveFrom), LanguageCatalog.LabelOf(normalizedTarget)));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // 每批单独限时 20 秒，多批截图另设整体上限。
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var timer = Stopwatch.StartNew();
        try
        {
            var translated = await provider.TranslateChunkedAsync(
                text, requestedSource, effectiveFrom, normalizedTarget, timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(translated))
                throw new TranslationException(Strings.translation_provider_returned_empty_translation_retry_switch.CurrentValue);

            return new TranslationOutcome
            {
                Text = translated,
                ProviderId = provider.Id,
                ProviderName = provider.Name,
                SourceLanguage = effectiveFrom,
                TargetLanguage = normalizedTarget,
                ElapsedMs = timer.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TranslationException(Strings.translation_request_timed_out_retry_switch_providers.CurrentValue);
        }
    }

    public void Dispose() => _http.Dispose();
}
