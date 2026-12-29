using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Localization;
using Screenshot.Ocr;
using Screenshot.Services;
using Screenshot.Translation;

namespace Screenshot.Views;

internal sealed class ProviderRowView
{
    public required string ProviderId { get; init; }
    public required string DisplayName { get; init; }
    public required bool IsEnabled { get; init; }
    public required string RowClass { get; init; }
    public required bool CanMoveUp { get; init; }
    public required bool CanMoveDown { get; init; }
    public required bool CanMoveToTop { get; init; }
    public required string MoveUpName { get; init; }
    public required string MoveDownName { get; init; }
    public required string MoveToTopName { get; init; }
}

public partial class ScreenshotSettingsView : Component
{
    private const int PathSaveDelayMs = 450;
    private const string TargetLanguageKey = "translation.target";
    private readonly ScreenshotService _service;
    private readonly TranslationPool _pool;
    private readonly OcrEngine _engine;
    private readonly List<ProviderRowView> _rows = [];
    private readonly List<TranslationProvider> _enabled;
    private readonly string[] _modelLabels = OcrEngine.Models.Select(m => m.Summary).ToArray();
    private readonly string[] _targetLabels = LanguageCatalog.TargetOptions.Select(o => o.Label).ToArray();
    private readonly ModelDialogState _modelDialog = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Action<Action> _postUi;

    private string _pathText;
    private int _modelIndex;
    private int _targetIndex;
    private string _statusText;
    private bool? _statusSuccess;
    private int _pathSaveVersion;
    private bool _disposed;

    internal ScreenshotSettingsView(ScreenshotService service, TranslationPool pool, OcrEngine engine)
    {
        PluginStyles.EnsureRegistered();
        _service = service;
        _pool = pool;
        _engine = engine;
        var sync = SynchronizationContext.Current;
        _postUi = action => { if (sync is not null) sync.Post(_ => action(), null); else action(); };
        _pathText = service.SaveDirectory;
        _modelIndex = Math.Max(0, OcrEngine.Models.ToList().IndexOf(engine.CurrentModel));
        var targetCode = service.Storage.Get(TargetLanguageKey);
        _targetIndex = Math.Max(0, LanguageCatalog.TargetOptions.ToList().FindIndex(o => o.Code == targetCode));
        _statusText = Strings.view_screenshot_settings_layout_changes_saved_automatically.CurrentValue;
        _enabled = pool.EnabledProviders.ToList();

        _modelDialog.Attach(engine, _postUi, () => { RefreshModel(); ShowStatus(Strings.view_screenshot_settings_layout_auto_saved.CurrentValue, true); });
        _modelDialog.Changed = RequestRender;
        RefreshList();
    }

    public Node RenderNodes() => Build();
    internal Action? RefreshRequested { get; set; }
    internal string PathText => _pathText;
    internal int ModelIndex => _modelIndex;
    internal int TargetIndex => _targetIndex;
    internal string StatusText => _statusText;
    internal IReadOnlyList<ProviderRowView> ProviderRows => _rows;
    internal ModelDialogState ModelDialog => _modelDialog;

    private string ContentClass => _modelDialog.Visible ? "sp-content sp-content-disabled" : "sp-content";
    private string StatusClass => _statusSuccess switch { true => "sp-status is-success", false => "sp-status is-error", _ => "sp-status" };

    private void RequestRender() { if (!_disposed) RefreshRequested?.Invoke(); }

    private void RefreshList()
    {
        _rows.Clear();
        foreach (var provider in _enabled.Concat(_pool.Providers.Except(_enabled)))
        {
            var index = _enabled.IndexOf(provider);
            var isEnabled = index >= 0;
            _rows.Add(new ProviderRowView
            {
                ProviderId = provider.Id,
                DisplayName = isEnabled ? $"{index + 1}.  {provider.Name}" : provider.Name,
                IsEnabled = isEnabled,
                RowClass = index == 0 ? "sp-provider-row is-top" : "sp-provider-row",
                CanMoveUp = isEnabled && index > 0,
                CanMoveDown = isEnabled && index < _enabled.Count - 1,
                CanMoveToTop = isEnabled && index > 1,
                MoveUpName = $"{Strings.view_screenshot_settings_layout_move_up.CurrentValue} {provider.Name}",
                MoveDownName = $"{Strings.view_screenshot_settings_layout_move_down.CurrentValue} {provider.Name}",
                MoveToTopName = $"{Strings.view_screenshot_settings_layout_move_top.CurrentValue} {provider.Name}",
            });
        }
        RequestRender();
    }

    internal void SetProviderEnabled(string id, bool enabled)
    {
        var provider = _pool.Providers.FirstOrDefault(p => p.Id == id);
        if (provider is null) return;
        var isEnabled = _enabled.Contains(provider);
        if (isEnabled == enabled) return;
        if (enabled) _enabled.Add(provider); else _enabled.Remove(provider);
        RefreshList();
        SaveProviders();
    }

    internal void ToggleProvider(string id)
    {
        var enabled = !_enabled.Any(p => p.Id == id);
        SetProviderEnabled(id, enabled);
    }

    internal void SelectAllProviders() { _enabled.AddRange(_pool.Providers.Except(_enabled)); RefreshList(); SaveProviders(); }
    internal void SelectNoneProviders() { _enabled.Clear(); RefreshList(); SaveProviders(); }

    internal void MoveProviderOffset(string id, int offset)
    {
        var index = _enabled.FindIndex(p => p.Id == id);
        if (index >= 0) MoveProviderTo(id, index + offset);
    }

    internal void MoveProviderTo(string id, int to)
    {
        var index = _enabled.FindIndex(p => p.Id == id);
        if (index < 0 || to < 0 || to >= _enabled.Count || index == to) return;
        var provider = _enabled[index];
        _enabled.RemoveAt(index);
        _enabled.Insert(to, provider);
        RefreshList();
        SaveProviders();
    }

    private void OnProviderChanged(string id, bool? value) { if (value is { } v) SetProviderEnabled(id, v); }
    private void OnSelectAllClick(PointerEvent e) => SelectAllProviders();
    private void OnSelectNoneClick(PointerEvent e) => SelectNoneProviders();

    private void OnPathInput(InputEvent e)
    {
        if (_disposed) return;
        _pathText = e.Value;
        var version = ++_pathSaveVersion;
        var token = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(PathSaveDelayMs, token).ConfigureAwait(false); _postUi(() => { if (!_disposed && version == _pathSaveVersion) CommitSaveDirectory(); }); }
            catch (OperationCanceledException) { }
        }, token);
    }

    private void OnPathBlur(FocusEvent e)
    {
        if (_disposed) return;
        _pathSaveVersion++;
        CommitSaveDirectory();
    }

    internal void SetPathForTest(string path, bool commitNow = false)
    {
        _pathText = path ?? string.Empty;
        if (commitNow) { _pathSaveVersion++; CommitSaveDirectory(); }
        else { _pathSaveVersion++; }
    }

    internal void CommitSaveDirectory()
    {
        var path = _pathText.Trim();
        if (path.Length > 0 && !Path.IsPathFullyQualified(path))
        {
            ShowStatus(Strings.view_screenshot_settings_layout_enter_full_folder_path_leave_empty.CurrentValue, false);
            return;
        }
        try
        {
            if (path.Length == 0) _service.SetSaveDirectory(string.Empty);
            else _service.SetSaveDirectory(path);
            ShowStatus(Strings.view_screenshot_settings_layout_auto_saved.CurrentValue, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowStatus(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, ex.Message), false);
        }
    }

    private void RefreshModel()
    {
        _modelIndex = Math.Max(0, OcrEngine.Models.ToList().IndexOf(_engine.CurrentModel));
        RequestRender();
    }

    internal void RequestModelIndex(int index)
    {
        if (_disposed || index < 0 || index >= OcrEngine.Models.Count) return;
        _modelDialog.Request(OcrEngine.Models[index]);
        RefreshModel();
        RequestRender();
    }

    private void OnModelSelected(int index) => RequestModelIndex(index);

    internal void SetTargetLanguageIndex(int index)
    {
        if (_disposed || index < 0 || index >= LanguageCatalog.TargetOptions.Count) return;
        _targetIndex = index;
        try
        {
            _service.Storage.Set(TargetLanguageKey, LanguageCatalog.TargetOptions[index].Code);
            ShowStatus(Strings.view_screenshot_settings_layout_auto_saved_default_language_takes_effect.CurrentValue, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowStatus(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, ex.Message), false);
        }
    }

    private void OnTargetSelected(int index) => SetTargetLanguageIndex(index);

    private void SaveProviders()
    {
        try
        {
            _pool.SetEnabled(_enabled.Select(p => p.Id));
            ShowStatus(_enabled.Count == 0
                ? Strings.view_screenshot_settings_layout_auto_saved_all_translation_providers_disabled.CurrentValue
                : string.Format(Strings.view_screenshot_settings_layout_auto_saved_providers_enabled.CurrentValue, _enabled.Count), true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _enabled.Clear(); _enabled.AddRange(_pool.EnabledProviders); RefreshList();
            ShowStatus(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, ex.Message), false);
        }
    }

    private void ShowStatus(string text, bool success)
    {
        _statusText = text;
        _statusSuccess = success;
        RequestRender();
    }

    private void OnModelConfirmClick(PointerEvent e) => _modelDialog.Confirm();
    private void OnModelCancelClick(PointerEvent e) => _modelDialog.Cancel();
    private void OnModelDialogKeyDown(KeyEvent e) { if (e.Key == "Escape") { e.PreventDefault(); e.StopPropagation(); _modelDialog.Cancel(); } }
    private void OnRootKeyDown(KeyEvent e) { if (e.Key == "Escape" && _modelDialog.Visible) { e.PreventDefault(); _modelDialog.Cancel(); } }

    private void OnDrawProgress(DrawingSurfacePaintContext context)
    {
        var b = context.ContentBox;
        context.DrawingContext.FillRoundRect(new AwAUI.RoundRect(new AwAUI.Rect(b.X, b.Y, b.Width, b.Height), 3), AwAUI.Color.FromRgb(60, 64, 72));
        var fill = (float)(b.Width * Math.Clamp(_modelDialog.Percent, 0, 100) / 100.0);
        if (fill > 0) context.DrawingContext.FillRoundRect(new AwAUI.RoundRect(new AwAUI.Rect(b.X, b.Y, fill, b.Height), 3), AwAUI.Color.FromRgb(0, 103, 192));
    }

    internal void DisposeView()
    {
        if (_disposed) return;
        CommitSaveDirectory();
        _disposed = true;
        _pathSaveVersion++;
        _modelDialog.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _rows.Clear();
        _enabled.Clear();
        RefreshRequested = null;
    }
}
