using System.Collections.ObjectModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using XTools.Contracts;
using Screenshot.Localization;
using Screenshot.Ocr;
using Screenshot.Services;
using Screenshot.Translation;

namespace Screenshot.Views;

/// <summary>截图工具设置页；卡片、字段、操作按钮与接口行模板都由 XAML 定义。</summary>
internal sealed partial class ScreenshotSettingsLayout : UserControl, ILayout
{
    private const int PathSaveDelayMs = 450;
    private const string TargetLanguageKey = "translation.target";

    private readonly OcrPalette _palette = new();
    private readonly TextBox _path;
    private readonly ComboBox _model;
    private readonly ComboBox _target;
    private readonly TextBlock _status;
    private readonly ObservableCollection<ProviderRowView> _rows = [];
    private readonly List<TranslationProvider> _enabled;
    private readonly ScreenshotService _service;
    private readonly TranslationPool _pool;
    private readonly OcrEngine _engine;
    private int _pathSaveVersion;
    private bool _disposed;

    public Control Root => this;
    public string? SearchBoxPlaceholder => null;

    public ScreenshotSettingsLayout(ScreenshotService service, TranslationPool pool, OcrEngine engine)
    {
        InitializeComponent();
        _service = service;
        _pool = pool;
        _engine = engine;
        _path = SaveDirectoryBox;
        _model = OcrModelBox;
        _target = TargetLanguageBox;
        _status = SaveStatus;

        // 初始值在订阅事件之前写入，避免打开设置页时触发保存。
        _path.Text = service.SaveDirectory;
        _model.ItemsSource = OcrEngine.Models.Select(static m => m.Summary).ToArray();
        ModelDialog.Attach(engine, PanelContent, ModelNotice, RefreshModel,
            () => ShowStatus(Strings.view_screenshot_settings_layout_auto_saved.CurrentValue, success: true));
        var targetOptions = LanguageCatalog.TargetOptions;
        _target.ItemsSource = targetOptions;
        var targetCode = service.Storage.Get(TargetLanguageKey);
        _target.SelectedItem = targetOptions.FirstOrDefault(option => option.Code == targetCode) ?? targetOptions[0];

        _status.Text = Strings.view_screenshot_settings_layout_changes_saved_automatically.CurrentValue;
        _status.Foreground = _palette.SecondaryText;
        ProviderList.ItemsSource = _rows;
        _enabled = pool.EnabledProviders.ToList();
        RefreshList();

        _path.TextChanged += OnPathTextChanged;
        _path.LostFocus += OnPathLostFocus;
        _target.SelectionChanged += OnTargetChanged;
    }

    private void RefreshList()
    {
        _rows.Clear();
        foreach (var provider in _enabled.Concat(_pool.Providers.Except(_enabled)))
        {
            var index = _enabled.IndexOf(provider);
            var isEnabled = index >= 0;
            var moveUp = $"{Strings.view_screenshot_settings_layout_move_up.CurrentValue} {provider.Name}";
            var moveDown = $"{Strings.view_screenshot_settings_layout_move_down.CurrentValue} {provider.Name}";
            var moveTop = $"{Strings.view_screenshot_settings_layout_move_top.CurrentValue} {provider.Name}";
            _rows.Add(new ProviderRowView
            {
                ProviderId = provider.Id,
                DisplayName = isEnabled ? $"{index + 1}.  {provider.Name}" : provider.Name,
                IsEnabled = isEnabled,
                Background = index == 0 ? _palette.AccentSoft : _palette.Well,
                CanMoveUp = isEnabled && index > 0,
                CanMoveDown = isEnabled && index < _enabled.Count - 1,
                CanMoveToTop = isEnabled && index > 1,
                MoveUpName = moveUp,
                MoveDownName = moveDown,
                MoveToTopName = moveTop,
            });
        }
    }

    private TranslationProvider? ResolveProvider(object? sender)
    {
        if (sender is not Control { DataContext: ProviderRowView row })
        {
            return null;
        }

        return _pool.Providers.FirstOrDefault(provider => provider.Id == row.ProviderId);
    }

    private void OnProviderClick(object? sender, RoutedEventArgs e)
    {
        if (ResolveProvider(sender) is not { } provider)
        {
            return;
        }

        if (_enabled.Contains(provider))
        {
            _enabled.Remove(provider);
        }
        else
        {
            _enabled.Add(provider);
        }

        RefreshList();
        SaveProviders();
    }

    private void OnMoveUpClick(object? sender, RoutedEventArgs e) => MoveProvider(sender, -1);

    private void OnMoveDownClick(object? sender, RoutedEventArgs e) => MoveProvider(sender, +1);

    private void OnMoveToTopClick(object? sender, RoutedEventArgs e) => MoveProviderTo(sender, 0);

    private void MoveProvider(object? sender, int offset)
    {
        if (ResolveProvider(sender) is { } provider)
        {
            var index = _enabled.IndexOf(provider);
            if (index >= 0)
            {
                MoveProviderTo(sender, index + offset);
            }
        }
    }

    private void MoveProviderTo(object? sender, int to)
    {
        if (ResolveProvider(sender) is not { } provider)
        {
            return;
        }

        var index = _enabled.IndexOf(provider);
        if (index < 0 || to < 0 || to >= _enabled.Count || index == to)
        {
            return;
        }

        _enabled.RemoveAt(index);
        _enabled.Insert(to, provider);
        RefreshList();
        SaveProviders();
    }

    private void OnSelectAllClick(object? sender, RoutedEventArgs e)
    {
        _enabled.AddRange(_pool.Providers.Except(_enabled).ToArray());
        RefreshList();
        SaveProviders();
    }

    private void OnSelectNoneClick(object? sender, RoutedEventArgs e)
    {
        _enabled.Clear();
        RefreshList();
        SaveProviders();
    }

    private void OnPathTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var version = ++_pathSaveVersion;
        // 目录输入采用短防抖，避免每敲一个字符就在磁盘上创建中间目录。
        DispatcherTimer.RunOnce(
            () =>
            {
                if (!_disposed && version == _pathSaveVersion)
                {
                    CommitSaveDirectory();
                }
            },
            TimeSpan.FromMilliseconds(PathSaveDelayMs));
    }

    private void OnPathLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _pathSaveVersion++;
        CommitSaveDirectory();
    }

    private void CommitSaveDirectory()
    {
        var path = _path.Text?.Trim() ?? string.Empty;
        if (path.Length > 0 && !Path.IsPathFullyQualified(path))
        {
            ShowStatus(Strings.view_screenshot_settings_layout_enter_full_folder_path_leave_empty.CurrentValue, success: false);
            return;
        }

        try
        {
            if (path.Length == 0)
            {
                if (_service.Storage.Get("saveDirectory") is { Length: > 0 })
                {
                    _service.SetSaveDirectory(string.Empty);
                }
            }
            else
            {
                var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_service.SaveDirectory));
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!string.Equals(fullPath, current, comparison))
                {
                    _service.SetSaveDirectory(path);
                }
            }

            ShowStatus(Strings.view_screenshot_settings_layout_auto_saved.CurrentValue, success: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowStatus(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, ex.Message), success: false);
        }
    }

    private void RefreshModel()
    {
        _model.SelectionChanged -= OnModelChanged;
        _model.SelectedIndex = OcrEngine.Models.ToList().IndexOf(_engine.CurrentModel);
        _model.SelectionChanged += OnModelChanged;
    }

    private void OnModelChanged(object? sender, SelectionChangedEventArgs e)
    {
        var index = _model.SelectedIndex;
        if (_disposed || index < 0 || index >= OcrEngine.Models.Count) return;
        ModelDialog.Request(OcrEngine.Models[index]);
    }

    private void OnTargetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var index = _target.SelectedIndex;
        var options = LanguageCatalog.TargetOptions;
        if (index < 0 || index >= options.Count)
        {
            return;
        }

        try
        {
            _service.Storage.Set(TargetLanguageKey, options[index].Code);
            ShowStatus(Strings.view_screenshot_settings_layout_auto_saved_default_language_takes_effect.CurrentValue, success: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowStatus(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, ex.Message), success: false);
        }
    }

    private void SaveProviders()
    {
        try
        {
            _pool.SetEnabled(_enabled.Select(static provider => provider.Id));
            ShowStatus(
                _enabled.Count == 0
                    ? Strings.view_screenshot_settings_layout_auto_saved_all_translation_providers_disabled.CurrentValue
                    : string.Format(
                        Strings.view_screenshot_settings_layout_auto_saved_providers_enabled.CurrentValue,
                        _enabled.Count),
                success: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _enabled.Clear();
            _enabled.AddRange(_pool.EnabledProviders);
            RefreshList();
            ShowStatus(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, ex.Message), success: false);
        }
    }

    private void ShowStatus(string text, bool success)
    {
        _status.Text = text;
        _status.Foreground = success ? _palette.Success : _palette.Error;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        ModelDialog.Dispose();
        _pathSaveVersion++;
        // 关闭设置页时写入尚未落盘的目录修改，避免防抖窗口内的最后一次输入丢失。
        CommitSaveDirectory();
        _path.TextChanged -= OnPathTextChanged;
        _path.LostFocus -= OnPathLostFocus;
        _model.SelectionChanged -= OnModelChanged;
        _target.SelectionChanged -= OnTargetChanged;
        _rows.Clear();
        _enabled.Clear();
        return ValueTask.CompletedTask;
    }
}

/// <summary>接口列表中一行的展示数据，由 XAML 数据模板绑定。</summary>
internal sealed class ProviderRowView
{
    public required string ProviderId { get; init; }
    public required string DisplayName { get; init; }
    public required bool IsEnabled { get; init; }
    public required IBrush Background { get; init; }
    public required bool CanMoveUp { get; init; }
    public required bool CanMoveDown { get; init; }
    public required bool CanMoveToTop { get; init; }
    public required string MoveUpName { get; init; }
    public required string MoveDownName { get; init; }
    public required string MoveToTopName { get; init; }
}
