using System.Globalization;
using System.Net;
using System.Text.Json;
using Screenshot.Localization;
using Screenshot.Ocr;
using Screenshot.Translation;
using Screenshot.Views;
using ScreenshotProbeShared;
using static ScreenshotProbeShared.TestAssert;

internal static class TranslationChecks
{
    public static async Task RunAsync(ProbeLayoutContext context, OcrEngine engine)
    {
        foreach (var (text, code) in new[]
        {
            ("No results found.", "en"), ("Hola mundo", "es"), ("Bonjour", "fr"),
            ("系统・帮助", "zh-Hans"), ("這是繁體中文", "zh-Hant"),
            ("Save changes Δ", "en"), ("こんにちは世界", "ja"), ("안녕하세요", "ko")
        })
            That(LanguageDetector.Detect(text) == code, $"Incorrect detection for {text}");

        var zh = CultureInfo.GetCultureInfo("zh-CN");
        That(LanguageCatalog.AutoTarget("ja", zh) == "zh-Hans" && LanguageCatalog.AutoTarget("zh-Hant", zh) == "en", "Wrong local direction");
        That(LanguageCatalog.AutoTarget("en", CultureInfo.GetCultureInfo("en-US")) != "en", "Auto English passthrough");
        That(LanguageCatalog.AutoTarget("ko", CultureInfo.GetCultureInfo("zh-TW")) == "zh-Hant", "Lost Chinese variant");

        var handler = new Responses();
        using var pool = new TranslationPool(new ProbeStorage(), handler);
        Task<TranslationOutcome> Run(string id, string input, string target = "auto", CancellationToken token = default)
            => pool.TranslateAsync(input, "auto", target, pool.Providers.Single(p => p.Id == id), token);

        handler.Add("""[{"translations":[{"text":"打开"}]},{"translations":[{"text":"关闭"}]}]""");
        var batch = await Run("microsoft", "  Open \r\n\n12:30\r\tClose  ", "zh-CN");
        That(batch.Text == "  打开 \r\n\n12:30\r\t关闭  " && handler.Bodies.Single() == """["Open","Close"]""", "Lost OCR whitespace or numeric line");
        handler.Add("""[{"translations":[{"text":"打开"}]}]""");
        await RejectAsync(Run("microsoft", "Open\nClose", "zh-CN"));

        handler.Add("""{"choices":[{"message":{"content":"合并"}}]}""");
        handler.Add("""{"choices":[{"message":{"content":"保存"}}]}""");
        handler.Add("""{"choices":[{"message":{"content":"取消"}}]}""");
        var lines = await Run("bilibiliFree", "Save\r\nCancel", "zh-Hans");
        That(lines.Text == "保存\r\n取消", "Merged model output should retry per line");

        handler.Add("""{"translation":"Good morning","base_resp":{"status_code":0}}""");
        var translated = await Run("volcengineFree", "早上好", "en");
        using var body = JsonDocument.Parse(handler.Bodies.Last());
        That(translated.TargetLanguage == "en" && body.RootElement.GetProperty("source_language").GetString() == "zh",
            "Volcengine should get the detected Chinese source");

        handler.Add("""{"input":"点我","ce":{"word":{"trs":[{"#text":"click me"}]}}}""");
        That((await Run("youdaoFree", "点我", "en")).Text == "click me", "Missing dictionary entry");
        handler.Add("""{"input":"other","fanyi":{"tran":"wrong"}}""");
        handler.Add("""{"data":{"entries":[{"entry":"测试","explain":"test"}]}}""");
        That((await Run("youdaoFree", "测试", "en")).Text == "test", "Accepted translation for unrelated input");
        handler.Add("""{"input":"Example","web_trans":{"web-translation":[{"key":"Example test","trans":[{"value":"错误"}]}]}}""");
        handler.Add("""{"data":{"entries":[{"entry":"Examples","explain":"错误"}]}}""");
        await RejectAsync(Run("youdaoFree", "Example", "zh-Hans"));

        handler.Add("{}", HttpStatusCode.TooManyRequests);
        await RejectAsync(Run("myMemory", "Hello", "zh-Hans"), Strings.provider_community_mymemory_free_quota_exhausted.CurrentValue);

        using var cancellation = new CancellationTokenSource();
        var requests = 0;
        try
        {
            await TextChunker.TranslateAsync("One\nTwo", 100, 1, (parts, _) =>
            {
                requests++;
                cancellation.Cancel();
                return Task.FromResult(parts.ToArray());
            }, cancellation.Token);
            throw new InvalidOperationException("Expected cancellation");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        That(requests == 1, "Cancellation did not stop the next batch");

        // A completed response can already be queued when the user clears the input.
        handler.Add("""[{"translations":[{"text":"打开"}]}]""");
        await using var panel = new TranslatePanelLayout(context, pool, engine, new ParsedInput("Open", "en", "zh-Hans"), null);
        panel.OnSearchTextChanged("Close");
        panel.OnSearchTextChanged("");
        UiPump.Dispatcher.Drain();
        That(!panel.View.HasResult && panel.View.InputText == "", "Stale translation overwrote cleared input");
    }

    private static async Task RejectAsync(Task<TranslationOutcome> request, string? message = null)
    {
        try { await request; }
        catch (TranslationProviderException ex) when (message is null || message == ex.Message) { return; }
        throw new InvalidOperationException("Expected provider error");
    }

    private sealed class Responses : HttpMessageHandler
    {
        private readonly Queue<(string Body, HttpStatusCode Status)> _queue = new();
        public List<string> Bodies { get; } = [];
        public void Add(string body, HttpStatusCode status = HttpStatusCode.OK) => _queue.Enqueue((body, status));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(token));
            var (body, status) = _queue.Dequeue();
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }
}
