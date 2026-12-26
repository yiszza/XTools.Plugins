using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Echoes;
using XTools.Contracts;
using Index.Localization;
using Index.Protocol;
using Index.Services;

namespace Index.Views;

/// <summary>
/// “索引状态”面板：读取一次索引服务状态并展示；服务缺席时给出提权建索引的入口。
/// 界面树定义在 IndexStatusLayout.axaml，本文件只处理状态探测、本地化与交互。
/// </summary>
internal sealed partial class IndexStatusLayout : UserControl, ILayout
{
    private readonly ILayoutContext _context;
    private readonly IPluginContext _plugin;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _cancellationToken;

    private IndexProbe? _lastProbe;
    private IndexLaunchResult? _launchResult;
    private int _probeVersion;
    private bool _reading = true;
    private bool _disposed;

    public IndexStatusLayout(ILayoutContext context, IPluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plugin);

        _context = context;
        _plugin = plugin;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        _cancellationToken = _lifetime.Token;

        InitializeComponent();

        RefreshButton.Click += OnRefreshHandler;
        OpenFolderButton.Click += OnOpenFolderHandler;
        LaunchHostButton.Click += OnLaunchHostHandler;
        TranslationProvider.OnCultureChanged += OnCultureChanged;

        KickProbe();
    }

    public Control Root => this;

    /// <summary>为空：搜索框在本面板里只读，避免与结果列表抢输入。</summary>
    public string? SearchBoxPlaceholder => null;

    public void OnSearchTextChanged(string text)
    {
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        Interlocked.Increment(ref _probeVersion);
        TranslationProvider.OnCultureChanged -= OnCultureChanged;

        RefreshButton.Click -= OnRefreshHandler;
        OpenFolderButton.Click -= OnOpenFolderHandler;
        LaunchHostButton.Click -= OnLaunchHostHandler;

        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _lifetime.Dispose();
        Content = null;
        return ValueTask.CompletedTask;
    }

    private void OnRefreshHandler(object? sender, RoutedEventArgs e) => KickProbe();

    private void OnOpenFolderHandler(object? sender, RoutedEventArgs e)
    {
        if (Directory.Exists(IndexAvailability.PulseIndexDirectory))
        {
            _context.Close(new CommandAction.OpenPath(IndexAvailability.PulseIndexDirectory));
        }
    }

    private void OnLaunchHostHandler(object? sender, RoutedEventArgs e) => OnLaunchHost();

    private void OnLaunchHost()
    {
        var result = IndexAvailability.LaunchPulseIndex(_plugin.PluginDirectory);
        _launchResult = result;
        _plugin.Log.Info(result.Message);

        Render();

        if (result.Started)
        {
            // 服务启动与建库需要时间，稍后再探一次，用真实状态替换提示。
            _ = RetryProbeAfterStartupAsync(Volatile.Read(ref _probeVersion));
        }
    }

    private async Task RetryProbeAfterStartupAsync(int probeVersion)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), _cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            IndexProbe probe;
            try
            {
                probe = await IndexAvailability.ProbeAsync(600, _cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (probe.Reachable && probe.Status is { Ready: true })
            {
                _context.Dispatcher.Post(() =>
                {
                    if (_disposed || probeVersion != Volatile.Read(ref _probeVersion))
                    {
                        return;
                    }

                    _reading = false;
                    _lastProbe = probe;
                    _launchResult = null;
                    Render();
                });
                return;
            }
        }
    }

    private void KickProbe()
    {
        if (_disposed)
        {
            return;
        }

        var probeVersion = Interlocked.Increment(ref _probeVersion);
        _reading = true;
        _lastProbe = null;
        _launchResult = null;
        Render();

        _ = ProbeAndApplyAsync(probeVersion);
    }

    private async Task ProbeAndApplyAsync(int probeVersion)
    {
        IndexProbe probe;
        try
        {
            probe = await IndexAvailability.ProbeAsync(900, _cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_disposed || probeVersion != Volatile.Read(ref _probeVersion))
        {
            return;
        }

        _context.Dispatcher.Post(() =>
        {
            if (_disposed || probeVersion != Volatile.Read(ref _probeVersion))
            {
                return;
            }

            _reading = false;
            _lastProbe = probe;
            _launchResult = null;
            Render();
        });
    }

    private void OnCultureChanged(object? sender, CultureInfo culture)
    {
        if (_disposed)
        {
            return;
        }

        // Echoes 会先通知本订阅者，再更新各文件翻译提供器；投递到下一轮 UI 消息可读到新语言。
        _context.Dispatcher.Post(Render);
    }

    private void Render()
    {
        if (_disposed)
        {
            return;
        }

        var ready = !_reading && _lastProbe is { Reachable: true, Status.Ready: true };
        StateDot.Classes.Set("ready", ready);
        StateDot.Classes.Set("warning", !_reading && !ready);
        Metrics.IsVisible = _lastProbe is { Reachable: true, Status: not null } && !_reading;
        DetailText.IsVisible = !_reading;
        if (_reading)
        {
            HeadlineText.Text = Strings.status_reading.CurrentValue;
            DetailText.Text = string.Empty;
            HintText.Text = string.Empty;
            HintText.IsVisible = false;
            OpenFolderButton.IsVisible = false;
            LaunchHostButton.IsVisible = false;
            return;
        }

        var indexFolderExists = Directory.Exists(IndexAvailability.PulseIndexDirectory);
        OpenFolderButton.IsVisible = indexFolderExists;

        if (_lastProbe is { Reachable: true, Status: { } status })
        {
            var backend = status.PipeName == IndexWire.PipeName
                ? Strings.status_backend_pulse.CurrentValue
                : Strings.status_backend_host.CurrentValue;
            var readiness = status.Ready
                ? Strings.status_ready.CurrentValue
                : Strings.status_not_ready.CurrentValue;
            var sideTable = status.PinyinReady
                ? Strings.status_side_table_ready.CurrentValue
                : Strings.status_side_table_missing.CurrentValue;

            HeadlineText.Text = string.Format(
                CultureInfo.CurrentCulture,
                Strings.status_headline.CurrentValue,
                backend,
                readiness);
            ItemsText.Text = status.ItemCount.ToString("N0", CultureInfo.CurrentCulture);
            RevisionText.Text = status.Revision.ToString(CultureInfo.CurrentCulture);
            ProtocolText.Text = $"v{status.ProtocolVersion}";
            PinyinText.Text = sideTable;
            DetailText.Text = string.Format(
                CultureInfo.CurrentCulture,
                Strings.status_pipe.CurrentValue,
                $@"\\.\pipe\{status.PipeName}");
            HintText.Text = status.Text;
            HintText.IsVisible = !status.Ready && !string.IsNullOrWhiteSpace(status.Text);
            LaunchHostButton.IsVisible = false;
            return;
        }

        HeadlineText.Text = Strings.status_offline_title.CurrentValue;
        DetailText.Text = indexFolderExists
            ? string.Format(
                CultureInfo.CurrentCulture,
                Strings.status_index_folder.CurrentValue,
                IndexAvailability.PulseIndexDirectory)
            : Strings.status_install_hint.CurrentValue;

        var canLaunch = IndexAvailability.PulseIndexAvailable(_plugin.PluginDirectory);
        LaunchHostButton.IsVisible = canLaunch;
        HintText.IsVisible = true;
        HintText.Text = _launchResult?.Message
            ?? (canLaunch
                ? Strings.status_build_hint.CurrentValue
                : string.Format(
                    CultureInfo.CurrentCulture,
                    Strings.status_missing_exe.CurrentValue,
                    Strings.pulse_exe_hint.CurrentValue));
    }
}
