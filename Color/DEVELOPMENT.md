# Color Picker Plugin — Developer Guide

This guide is for maintaining the Color Picker plugin. User documentation lives in [README.md](README.md) and [README.zh.md](README.zh.md). Shared host and packaging rules are in [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and handlers | `ColorPlugin.cs` | Creates the store, overlay presenter, and picker session; exposes `pick` (action) and `palette` (UI). |
| Screen capture | `Capture/ScreenCapture.cs`, `DesktopFrame.cs`, `ScreenGeometry.cs` | Captures one desktop snapshot, maps per-display geometry, and tracks display topology/cursor position. |
| Picker session | `Services/PickerSession.cs` | Enforces one active session, waits for the launcher to hide, captures once, drives the overlay, writes the default clipboard format, records recent colors, and cleans up on cancel/topology changes/unload. |
| Color rules | `Services/ColorCodec.cs` | Parses `#RGB`, `#RRGGBB`, `rgb(...)`, and `hsl(...)`; formats HEX/RGB/HSL; validates the stored default format. |
| Storage | `Services/ColorStore.cs` | Stores `format.v1` and `recent.v1` in `IPluginStorage`; keeps at most 20 deduplicated `#RRGGBB` entries and falls back safely on damaged values. |
| UI | `Views/PickerOverlay*.cs`, `Views/PickerGeometry.cs`, `Views/ColorLayout.cs`, `Theme` helpers | Overlay magnifier/input handling, converter panel, recent swatches, copy actions, and Fluent theme colors. |
| Localization | `../Color.Localization` | Echoes-generated `Color.Localization.Strings`. |

## Behavior contracts

- `pick` returns `CommandAction.Hide` immediately and continues in a plugin-owned cancellable task; do not bind the whole session to the command token.
- The picker uses the format stored in `format.v1` when confirming. Default is HEX. The overlay shows a HEX preview, but copying must use the selected default format.
- Overlay input: left click/Enter confirms, right click/Esc cancels, and arrow keys nudge the sample by one pixel.
- Only one picker session may run. A capture failure, display topology change, plugin disable, or unload must close the overlay and release the desktop snapshot.
- `palette` accepts a command prefix plus color text and raw recognized color expressions. Invalid input preserves the original text, disables copy, and shows the validation error.

## UI and threading

- Overlay and panel work runs through the host dispatcher. Capture/geometry work is isolated from the UI thread.
- Recent colors update only after a successful clipboard write. Clear-history requires explicit confirmation.
- Keep Fluent/theme brushes consistent between dark and light variants. The probe checks layout and visual states.

## Build and verification

```powershell
dotnet build .\Color\Color.csproj -c Release
dotnet run --project .\tools\ColorProbe\ColorProbe.csproj -c Release
```

`ColorProbe` covers parsing/formatting, storage, session concurrency, overlay geometry/input, default-format copy behavior, UI states, and cleanup. It also supports `--screenshot <path> [light|dark] [width] [scale]`.

Publish with `tools/publish-plugin.ps1` (id `color`). Keep README files user-focused.
