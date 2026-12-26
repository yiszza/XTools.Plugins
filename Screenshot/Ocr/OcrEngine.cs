using Screenshot.Localization;
using System.Diagnostics;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.ModelProvider;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;
using XTools.Contracts;

namespace Screenshot.Ocr;

internal sealed record OcrModelInfo(string Id, string Name, string Summary, OcrModelPackage? Package = null);

/// <summary>串行执行本地识别，首次识别或切换档位后按需加载模型。</summary>
internal sealed class OcrEngine : IAsyncDisposable
{
    public const string DefaultModelId = "tiny";

    public const string ModelStorageKey = "ocr.model";

    private const int DetectorLimitSideLength = 1500;

    private readonly IPluginLogger _log;
    private readonly IPluginStorage _storage;
    private readonly string _dataDirectory;
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _switchGate = new(1, 1);

    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

    private PaddleOcrAll? _model;

    private OcrModelInfo? _loadedModel;

    private OcrModelInfo _currentModel = Models[0];

    private volatile bool _disposed;

    public static IReadOnlyList<OcrModelInfo> Models { get; } = new OcrModelInfo[]
    {
        new("tiny", "PP-OCRv6 Tiny", Strings.ocr_model_fast.CurrentValue),
        new("small", "PP-OCRv6 Small", Strings.ocr_model_balanced.CurrentValue,
            new("Small", 25, 31142400, "96E3FCFB4B6D3BD7365BC000003E1534ABFE86605631E69E0F3793F33D8F0755")),
        new("medium", "PP-OCRv6 Medium", Strings.ocr_model_accurate.CurrentValue,
            new("Medium", 96, 138690048, "369FAB3621A5976E010AA7A9891B5453A5A9778C1C600260202CDC2C7D73DBD9"))
    };

    public OcrModelInfo CurrentModel => Volatile.Read(ref _currentModel);
    public OcrModelInfo? MissingPreference { get; private set; }
    public event Action? ModelChanged;

    public OcrEngine(IPluginContext context, HttpMessageHandler? handler = null)
    {
        _log = context.Log;
        _storage = context.Storage;
        _dataDirectory = context.DataDirectory;
        _client = handler is null ? new HttpClient() : new HttpClient(handler);
    }

    public static OcrModelInfo ResolveModel(string? id) =>
        Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Models[0];

    // Never start network activity or overwrite a missing preference during startup.
    public async Task RestoreAsync(CancellationToken token)
    {
        var preferred = ResolveModel(_storage.Get(ModelStorageKey));
        if (preferred.Package is not { } package) return;
        try
        {
            using var file = await Task.Run(() => package.OpenVerified(package.CachePath(_dataDirectory)), token)
                .ConfigureAwait(false);
            if (file != null)
            {
                _currentModel = preferred;
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"OCR 缓存读取失败：{ex.Message}");
        }
        MissingPreference = preferred;
    }

    public bool NeedsDownload(OcrModelInfo model) =>
        model.Package is { } package && !File.Exists(package.CachePath(_dataDirectory));

    // Serialize switches while keeping the active model available during a download.
    // False means the picker must obtain explicit permission before making any network request.
    public async Task<bool> TrySwitchAsync(OcrModelInfo selected, bool allowDownload, IProgress<int>? progress, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var ct = linked.Token;
        await _switchGate.WaitAsync(ct);
        try
        {
            if (selected == CurrentModel) return true;
            var changed = await Task.Run(() => PrepareAndSwitchAsync(selected, allowDownload, progress, ct), ct);
            if (changed) ModelChanged?.Invoke();
            return changed;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.Error($"OCR 模型切换失败：{selected.Name}", ex);
            throw;
        }
        finally { _switchGate.Release(); }
    }

    private async Task<bool> PrepareAndSwitchAsync(OcrModelInfo selected, bool allowDownload, IProgress<int>? progress, CancellationToken token)
    {
        var provider = GetProvider(selected);
        if (provider is null)
        {
            if (!allowDownload) return false;
            var package = selected.Package!;
            await package.InstallAsync(_client, package.CachePath(_dataDirectory), progress, token);
            provider = GetProvider(selected) ?? throw new InvalidDataException(selected.Name);
        }

        await _gate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var next = LoadRecognizer(selected, provider);
            try
            {
                token.ThrowIfCancellationRequested();
                _storage.Set(ModelStorageKey, selected.Id);
            }
            catch
            {
                next.Dispose();
                throw;
            }
            var previous = _model;
            _model = next;
            _loadedModel = selected;
            MissingPreference = null;
            Volatile.Write(ref _currentModel, selected);
            previous?.Dispose();
            return true;
        }
        finally { _gate.Release(); }
    }

    private PaddleOcrModelBundle? GetProvider(OcrModelInfo model)
    {
        if (model.Package is not { } package) return ChineseV6TinyModels.Default;
        using var file = package.OpenVerified(package.CachePath(_dataDirectory));
        return file is null ? null : package.Load(file);
    }

    public OcrDocument Recognize(BgraImage image, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _gate.Wait(cancellationToken);
        try
        {
            PaddleOcrAll recognizer = EnsureModel();
            cancellationToken.ThrowIfCancellationRequested();
            long timestamp = Stopwatch.GetTimestamp();
            PaddleOcrResult result = recognizer.Run(image.Pixels, image.Width, image.Height, image.Stride, ImagePixelFormat.Bgra32);
            TimeSpan elapsedTime = Stopwatch.GetElapsedTime(timestamp);
            IReadOnlyList<OcrRow> rows = ReadingOrder.BuildRows(result.Lines);
            OcrDocument document = new OcrDocument(rows, result.DetectedCount, elapsedTime);
            _log.Debug($"识别完成（{_loadedModel?.Name}）：{image.Width}×{image.Height}，检测 {result.DetectedCount} 个文本框，{document.LineCount} 行 / {rows.Count} 视觉行，用时 {elapsedTime.TotalMilliseconds:F0} ms。");
            return document;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _lifetime.Cancel();
        _client.Dispose();
        _lifetime.Dispose();
        bool acquired;
        try
        {
            acquired = await _gate.WaitAsync(TimeSpan.FromSeconds(2L)).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        if (!acquired)
        {
            _log.Warn("插件卸载时有识别任务仍在运行，已跳过模型释放。");
            return;
        }
        try
        {
            _model?.Dispose();
            _model = null;
            _loadedModel = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private PaddleOcrAll EnsureModel()
    {
        OcrModelInfo selected = Volatile.Read(ref _currentModel);
        var model = _model;
        if (model != null && ReferenceEquals(_loadedModel, selected))
        {
            return model;
        }
        var provider = GetProvider(selected);
        if (provider is null)
        {
            MissingPreference = selected;
            Volatile.Write(ref _currentModel, selected = Models[0]);
            provider = ChineseV6TinyModels.Default;
        }
        _model = LoadRecognizer(selected, provider);
        _loadedModel = selected;
        model?.Dispose();
        return _model;
    }

    private PaddleOcrAll LoadRecognizer(OcrModelInfo selected, PaddleOcrModelBundle provider)
    {
        long timestamp = Stopwatch.GetTimestamp();
        PaddleOcrOptions options = new PaddleOcrOptions
        {
            UseDirectionClassification = true,
            Detector = new PaddleOcrDetectorOptions
            {
                LimitSideLength = DetectorLimitSideLength
            }
        };
        var recognizer = PaddleOcrAll.Load(provider, options);
        _log.Info($"OCR 模型已加载：{selected.Name}（{selected.Summary}），检测长边 {DetectorLimitSideLength}，{recognizer.EffectiveLineWorkerCount} 个识别 worker，用时 {Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds:F0} ms。");
        return recognizer;
    }
}
