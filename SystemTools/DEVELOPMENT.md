# System Tools Plugin — Developer Guide

This guide is for maintaining the System Tools plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). Shared host contracts are in [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and command handlers | `SystemToolsPlugin.cs` | Registers all 44 command handlers, opens Windows tools/settings/apps, reads local system information, and builds result lists. |
| Confirmation layer | `ConfirmationService.cs`, `Views/ConfirmationDialogView.awaui`, `Styles/Confirmation.css`, `Services/PluginStyles.cs` | `ConfirmationRequiredHandler` wraps dangerous actions; `AwAuiConfirmationService` serializes AwAUI dialog windows with extracted CSS. Failures/cancel/Esc always fail closed. |
| Result formatting | `SystemInfoFormat.cs` | Formats byte sizes, uptime, memory, addresses, and disk rows consistently. |
| Localization | `../SystemTools.Localization` | Echoes-generated `SystemTools.Localization.Strings`. |

The plugin has no layout page; result commands use `CommandResultItem`, Windows tools are opened through standard shell/process APIs, and high-risk actions open the AwAUI confirmation window.

## Command groups and contracts

- Power/session: `lock`, `sleep`, `shutdown`, `restart`, `power-options`, `empty-recycle`, `open-recycle`, `restart-explorer`.
- Windows settings/tools: `open-settings`, `sys-pages`, `control-panel`, `appwiz`, `date-time`, `task-manager`, `services`, `device-manager`, `env-vars`, `registry`, `event-viewer`, `resource-monitor`, `perf-monitor`, `task-scheduler`, `msconfig`, `startup-folder`, `disk-management`, `disk-cleanup`, `open-temp`, `open-hosts`, `network-connections`.
- Information/results: `flush-dns`, `ip`, `mac`, `disks`, `sys-summary`.
- App launchers: `sysinfo`, `dxdiag`, `cmd`, `powershell`, `terminal`, `notepad`, `calc`, `snip`, `volume-mixer`.

## Safety invariants

- `DangerousActionPrompts.CommandIds` must remain exactly `sleep`, `shutdown`, `restart`, `empty-recycle`, and `restart-explorer`. Wrap each with `ConfirmationRequiredHandler`; never call the inner handler directly from `GetHandlers`.
- Confirmation dialogs are serialized with a semaphore and shown as a centered AwAUI window, so hotkey activation does not require resizing the launcher. Cancellation closes the dialog and resolves as rejection.
- `PreserveLauncherOnHotkey => true` keeps the owner visible. A confirmation exception, cancellation, Esc, close request, or unavailable host window must return without executing the action.
- `lock` is intentionally immediate and is not in the dangerous list.
- No command declares a default hotkey in the manifest.

## Process and result notes

- Launch native Windows tools with their standard executables/settings URIs. `cmd` and PowerShell start in the user profile directory; `terminal` only works when Windows Terminal is installed.
- `sys-pages` returns a curated list of common Settings pages.
- `ip`, `mac`, and `sys-summary` expose copyable result text; `disks` opens the selected drive.
- `flush-dns` runs `ipconfig /flushdns` and surfaces command failure/output rather than hiding errors.
- Keep descriptions and keywords synchronized with `plugin.json`, `SystemToolsPlugin.cs`, and both localization files.

## Build and verification

```powershell
dotnet build .\SystemTools\SystemTools.csproj -c Release
dotnet build .\tests\SystemTools.Tests\SystemTools.Tests.csproj -c Release
```

The xUnit project references the plugin and verifies manifest/handler correspondence and command logic. It cannot safely exercise real sleep/shutdown/restart, so those handlers are tested through fakes/confirmation wrapping. Manually verify safe read-only actions (`ip`, `mac`, `disks`, `sys-summary`) and non-destructive launchers on a real XTools host.

Publish with `tools/publish-plugin.ps1` (id `systemtools`).
