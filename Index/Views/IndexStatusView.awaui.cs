using System.Globalization;
using AwAUI.UI;
using Echoes;
using XTools.Contracts;
using Index.Localization;
using Index.Protocol;
using Index.Services;

namespace Index.Views;

/// <summary>索引状态面板的 AwAUI 节点视图与状态探测逻辑；标记在 IndexStatusView.awaui。</summary>
public partial class IndexStatusView : Component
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

    private string _stateDotClass = "idx-dot";
    private bool _showMetrics;
    private bool _showDetail;
    private bool _showHint;
    private bool _showOpenFolder;
    private bool _showLaunchHost;
    private string _headlineText = string.Empty;
    private string _itemsText = string.Empty;
    private string _revisionText = string.Empty;
    private string _protocolText = string.Empty;
    private string _pinyinText = string.Empty;
    private string _detailText = string.Empty;
    private string _hintText = string.Empty;

    public IndexStatusView(ILayoutContext context, IPluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plugin);
        PluginStyles.EnsureRegistered();
        _context = context;
        _plugin = plugin;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        _cancellationToken = _lifetime.Token;
        TranslationProvider.OnCultureChanged += OnCultureChanged;
        KickProbe();
    }

    public Node RenderNodes() => Build();

    internal Action? RefreshRequested { get; set; }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _probeVersion);
        TranslationProvider.OnCultureChanged -= OnCultureChanged;
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        try { _lifetime.Dispose(); } catch (ObjectDisposedException) { }
        RefreshRequested = null;
    }

    private void RequestRender()
    {
        if (!_disposed) RefreshRequested?.Invoke();
    }

    private void OnRefreshClick(PointerEvent e) => KickProbe();

    private void OnOpenFolderClick(PointerEvent e)
    {
        if (Directory.Exists(IndexAvailability.PulseIndexDirectory))
            _context.Close(new CommandAction.OpenPath(IndexAvailability.PulseIndexDirectory));
    }

    private void OnLaunchHostClick(PointerEvent e) => OnLaunchHost();

    private void OnLaunchHost()
    {
        var result = IndexAvailability.LaunchPulseIndex(_plugin.PluginDirectory);
        _launchResult = result;
        _plugin.Log.Info(result.Message);
        Render();
        if (result.Started) _ = RetryProbeAfterStartupAsync(Volatile.Read(ref _probeVersion));
    }

    private async Task RetryProbeAfterStartupAsync(int probeVersion)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), _cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }

            IndexProbe probe;
            try
            {
                probe = await IndexAvailability.ProbeAsync(600, _cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }

            if (probe.Reachable && probe.Status is { Ready: true })
            {
                _context.Dispatcher.Post(() =>
                {
                    if (_disposed || probeVersion != Volatile.Read(ref _probeVersion)) return;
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
        if (_disposed) return;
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
        catch (OperationCanceledException) { return; }
        if (_disposed || probeVersion != Volatile.Read(ref _probeVersion)) return;
        _context.Dispatcher.Post(() =>
        {
            if (_disposed || probeVersion != Volatile.Read(ref _probeVersion)) return;
            _reading = false;
            _lastProbe = probe;
            _launchResult = null;
            Render();
        });
    }

    private void OnCultureChanged(object? sender, CultureInfo culture)
    {
        if (_disposed) return;
        _context.Dispatcher.Post(Render);
    }

    private void Render()
    {
        if (_disposed) return;
        var ready = !_reading && _lastProbe is { Reachable: true, Status.Ready: true };
        _stateDotClass = ready ? "idx-dot is-ready" : (_reading ? "idx-dot" : "idx-dot is-warning");
        _showMetrics = _lastProbe is { Reachable: true, Status: not null } && !_reading;
        _showDetail = !_reading;
        if (_reading)
        {
            _headlineText = Strings.status_reading.CurrentValue;
            _detailText = string.Empty;
            _hintText = string.Empty;
            _showHint = false;
            _showOpenFolder = false;
            _showLaunchHost = false;
            RequestRender();
            return;
        }

        var indexFolderExists = Directory.Exists(IndexAvailability.PulseIndexDirectory);
        _showOpenFolder = indexFolderExists;
        if (_lastProbe is { Reachable: true, Status: { } status })
        {
            var backend = status.PipeName == IndexWire.PipeName
                ? Strings.status_backend_pulse.CurrentValue
                : Strings.status_backend_host.CurrentValue;
            var readiness = status.Ready
                ? Strings.status_ready.CurrentValue
                : Strings.status_not_ready.CurrentValue;
            _pinyinText = status.PinyinReady
                ? Strings.status_side_table_ready.CurrentValue
                : Strings.status_side_table_missing.CurrentValue;
            _headlineText = string.Format(CultureInfo.CurrentCulture, Strings.status_headline.CurrentValue, backend, readiness);
            _itemsText = status.ItemCount.ToString("N0", CultureInfo.CurrentCulture);
            _revisionText = status.Revision.ToString(CultureInfo.CurrentCulture);
            _protocolText = $"v{status.ProtocolVersion}";
            _detailText = string.Format(CultureInfo.CurrentCulture, Strings.status_pipe.CurrentValue, $@"\\.\pipe\{status.PipeName}");
            _hintText = status.Text;
            _showHint = !status.Ready && !string.IsNullOrWhiteSpace(status.Text);
            _showLaunchHost = false;
            RequestRender();
            return;
        }

        _headlineText = Strings.status_offline_title.CurrentValue;
        _detailText = indexFolderExists
            ? string.Format(CultureInfo.CurrentCulture, Strings.status_index_folder.CurrentValue, IndexAvailability.PulseIndexDirectory)
            : Strings.status_install_hint.CurrentValue;
        var canLaunch = IndexAvailability.PulseIndexAvailable(_plugin.PluginDirectory);
        _showLaunchHost = canLaunch;
        _showHint = true;
        _hintText = _launchResult?.Message
            ?? (canLaunch
                ? Strings.status_build_hint.CurrentValue
                : string.Format(CultureInfo.CurrentCulture, Strings.status_missing_exe.CurrentValue, Strings.pulse_exe_hint.CurrentValue));
        RequestRender();
    }
}
