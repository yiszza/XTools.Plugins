# PowerDisplay Brightness Plugin — Developer Guide

This guide is for maintaining the PowerDisplay brightness plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). Shared host contracts are in [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and handlers | `PowerDisplayPlugin.cs` | Creates `DisplayController`; exposes `panel` (UI), `brightness-up` / `brightness-down` (actions), and `quick` (results). Starts warm-up and event watching without blocking plugin initialization. |
| Display controller | `Services/DisplayController.cs` | Serializes discovery, keeps monitor state, applies linked/individual brightness, persists settings, restores brightness after events, and owns lifecycle/disposal. |
| Enumeration | `Services/DisplayEnumerator.cs` | Enumerates physical active display targets and stable monitor identities. |
| Hardware access | `Services/DisplayMonitor.cs`, `Services/NativeDisplay.cs` | Prefers the Dxva2 high-level brightness API and falls back to VCP `0x10` DDC/CI reads/writes. |
| Event watching | `Services/DisplayEventWatcher.cs` | Listens for Windows display device and power resume events on a dedicated message window/thread. |
| UI | `Views/DisplayPanelContentView.awaui`, `Views/DisplayPanelContentView.awaui.cs`, `Views/DisplayPanelView.cs`, `Styles/PowerDisplay.css`, `Services/PluginStyles.cs` | Per-display cards, AwAUI sliders, percentages, link/restore toggles, refresh, and error/status messages. Markup is `.awaui`, styling is CSS, and `DisplayPanelView` is a thin `ILayout` adapter. |
| Localization | `../PowerDisplay.Localization` | Echoes-generated `PowerDisplay.Localization.Strings`. |

## Controller contracts and storage

- Display discovery and hardware I/O must stay off the UI thread. `StartWarmUp` and `StartEventWatcher` are intentionally non-blocking so plugin load remains inside the host's five-second budget.
- Storage keys: `linked` (`0`/`1`), `restore` (`0`/`1`, default enabled), `step` (default 10, clamped 5–50), and `brightness:<monitor-id>` for the last successful value.
- Linked mode makes one slider write propagate to every controllable display. Individual changes write only the affected monitor.
- Slider and `quick` result brightness is applied only after release/activation. `brightness-up` and `brightness-down` execute immediately.
- `quick` matches English/Chinese brightness phrases with an optional 0–100 value. With no value it lists current percentages; with multiple displays and a value it offers an Apply-to-all entry plus one per monitor.
- Restore-after-wake must use the last **successful** value, not a failed write. Disconnected monitors must be removed without throwing.

## Hardware boundaries

- Unsupported DDC/CI displays are expected; enumerate only physical targets with a usable brightness control and show a clear empty state otherwise.
- Try Dxva2 first, then VCP `0x10`; some monitors expose incomplete capability strings.
- Preserve stable monitor identity across sessions so saved brightness/state follows the monitor rather than a transient enum index.
- Handle display arrival/removal, resume events, cancellation, and plugin unload without leaking watcher threads or handles.

## Build and verification

```powershell
dotnet build .\PowerDisplay\PowerDisplay.csproj -c Release
dotnet run --project .\tools\PowerDisplayProbe\PowerDisplayProbe.csproj -c Release -- --diag
```

Probe modes:

- `--diag`: read-only enumeration and brightness diagnostics.
- `--controller-test`: exercises controller writes and restores the starting value; use only on a monitor you can safely adjust.
- Default mode enumerates targets and supports `--set <name> <percent>` for targeted hardware checks.

The panel uses AwAUI controls and has no Avalonia dependency. Verify on both a machine with multiple external DDC/CI monitors and one with none. Test link mode, wake restore, hot-plug, cancellation, and plugin disable/re-enable.

Publish with `tools/publish-plugin.ps1` (id `power-display`).
