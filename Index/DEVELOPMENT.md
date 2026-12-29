# File Search (file-index) Plugin — Developer Guide

This guide is for maintaining the File Search plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). See [../xtools-plugins-dev.md](../xtools-plugins-dev.md) for host contracts.

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry | `IndexPlugin.cs` | Exposes `search` (results) and `status` (UI); querying does not require elevation. |
| Search handler | `Handlers/FileSearchHandler.cs` | `IResultsCommandHandler`, `IInputMatcher`, and fallback matcher. Strips command prefixes, limits queries, calls the pipe client, builds result items, and opens the selected path. |
| Status handler | `Handlers/IndexStatusHandler.cs`, `Views/IndexStatusView.awaui`, `Views/IndexStatusView.awaui.cs`, `Views/IndexStatusLayout.cs`, `Styles/Index.css` | Displays readiness, backend, item count, revision, protocol, pinyin side table, index folder, refresh, and elevated build action. Markup is `.awaui`, styling is CSS, and `IndexStatusLayout` is a thin `ILayout` adapter returning plain nodes through `BuildNode()`. |
| Availability and launch | `Services/IndexAvailability.cs` | Resolves Pulse's installed or bundled `Pulse.Index.exe`, launches it with `--ensure-service-state` through UAC when available, and exposes `C:\ProgramData\Pulse\Index`. |
| Pipe protocol and client | `IndexProtocol.cs`, `IndexPipeClient.cs` | Named-pipe client and protocol contracts shared with the Pulse index runtime. |

## Search handler contract

- `IsFallback => true` allows raw filenames without a prefix. Recognized prefixes are stripped only when followed by whitespace or end-of-input.
- Input is trimmed, capped at 256 characters, and queried through `\\.\pipe\PulseIndex` (or the client's default pipe).
- All hits (up to 24) use bundled SVGs from `icons/types`. `Services/FileTypeIcons.cs` checks the directory flag first, then matches the final extension case-insensitively. Unknown extensions and extensionless files share a generic file icon.
- Query timeout is 800 ms, leaving margin inside the host's 2-second query budget. Cancellation and service unavailability return an empty list instead of throwing to the host.
- A result ID is the full path; activation returns `CommandAction.OpenPath(itemId)`. Missing service or errors are logged without blocking the launcher.

## Status and elevation

[The status panel](Views/IndexStatusView.awaui) opens with a loading message. [IndexStatusView.awaui.cs](Views/IndexStatusView.awaui.cs) applies the probe result on the UI thread and raises `LayoutInvalidated` so the host rebuilds the node tree. The [launcher](../xtools-plugins-dev.md#launcher-layouts) measures the updated content and adjusts the window height. Keep the title and actions outside the scrolling details area.

- `Services/IndexKeepAlive.cs` maintains a separate pipe from initialization through disposal. It drains broadcasts, reconnects after disconnects and requests SERVICE_START without elevation. Search and status queries keep their short-lived pipes.
- Status reports service reachability, ready state, item count, revision, protocol version, pinyin side-table status, and the backend label.
- `Build index` / `建立索引` calls `IndexAvailability.LaunchPulseIndex`; this triggers one UAC prompt and runs `Pulse.Index.exe --ensure-service-state`.
- Resolution order is the installed Pulse runtime under `C:\Program Files\Pulse` (through `app-current.json`), then a bundled `PulseIndex\Pulse.Index.exe` in `PluginDirectory`.
- The service only reads NTFS change records and must never modify indexed files.

## Build and verification

```powershell
dotnet build .\Index\Index.csproj -c Release
dotnet run --project .\tools\IndexProbe\IndexProbe.csproj -c Release -- readme 10
```

`IndexProbe` accepts a search term, result limit, optional report path, and optional pipe name. Its status/query checks require a running and ready Pulse index service; verify both an elevated and a standard user token because queries must work without administrator rights.

Open `index status` in XTools and refresh the panel. The status view uses AwAUI nodes and `Styles/Index.css`; there is no Avalonia dependency. Check the ready, pending and offline states in English and Chinese. Verify that long messages wrap, the details scroll at the height limit and the panel shrinks again when the message clears.

Publish with `tools/publish-plugin.ps1` (id `file-index`). If a bundled `PulseIndex` directory is used, verify it is preserved in the package and does not include host-owned files.
