# Bookmarks Plugin — Developer Guide

This guide is for maintaining the Bookmarks plugin. User-facing documentation lives in [README.md](README.md) and [README.zh.md](README.zh.md). For host contracts, localization, packaging, and lifecycle rules shared by all plugins, see [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and handlers | `BookmarksPlugin.cs` | Initializes the store once, exposes `find` (results) and `manage` (UI) handlers, and disposes the store. |
| Command parsing | `Services/BookmarkInputParser.cs` | Parses `go`, search prefixes, manager triggers, the add-form URL prefix, and direct HTTP/HTTPS URLs. |
| Search and activation | `Services/BookmarkSearch.cs`, `Services/BookmarkActivator.cs` | Ranks custom and imported entries, returns at most 12 results, and opens validated URLs. |
| Persistence | `Services/BookmarkStore.cs` | Loads and atomically saves `bookmarks.v1.json` in `IPluginContext.DataDirectory`; serializes mutations, validates schema, handles import commit/refresh/source removal, and protects corrupt or newer files. |
| Chromium import | `Services/ChromiumReader.cs` | Reads Chrome/Edge Chromium `Bookmarks` JSON as read-only data. Enforces 32 MiB file size, depth 128, 50,000-node cap, stable item IDs, and valid HTTP/HTTPS URLs. |
| URL rules | `Services/UrlPolicy.cs` | Validates absolute HTTP/HTTPS URLs, title length (120), and aliases (`[A-Za-z0-9_-]{1,32}`); computes canonical URL keys without discarding path/query case. |
| UI | `Views/*` | Website manager, source list, import preview/confirmation, shortcut form, item rows, filters, paging, and status banners. |
| Localization | `../Bookmarks.Localization` | Echoes-generated `Bookmarks.Localization.Strings` from `Translations/bookmarks*.toml`. |

## Behavior contracts

- `find` is both `IResultsCommandHandler` and `IInputMatcher`. `go <alias>` performs exact-alias activation only. Other prefixes search titles, aliases, URLs, hosts, and folders. Bare search triggers return pinned/recent entries.
- `manage` is both `IUiCommandHandler` and `IInputMatcher`. `manage <url>` and `收藏网址 <url>` prefill the add form; other manager triggers open the manager without a prefilled URL. A direct valid HTTP/HTTPS URL opens the add form.
- Custom shortcuts are editable and can be pinned. Imported items are read-only; saving one as a shortcut creates a separate custom entry. Removing an import source deletes only that snapshot and never touches browser files.
- Import preview must complete before persistence changes. Replacing an existing source requires confirmation; replacing it with an empty snapshot requires a second confirmation.
- Store failures preserve existing data and surface a user-visible error. Never fix a corrupt or unsupported file by overwriting it.

## Data and concurrency

- `bookmarks.v1.json` is the only durable source snapshot. Writes are serialized and committed through an atomic temporary-file replacement.
- A source identifies a browser/profile snapshot and its timestamp; items keep stable IDs and never receive custom aliases.
- Search and activation must not perform network work or download favicons.

## Build and verification

Run from the repository root:

```powershell
dotnet build .\Bookmarks\Bookmarks.csproj -c Release
dotnet run --project .\tools\BookmarksProbe\BookmarksProbe.csproj -c Release
```

`BookmarksProbe` covers URL policy, Chromium reader boundaries, store/concurrency/corruption behavior, search ordering, large-library search, UI state, and clipboard/activation edges. Use `--screenshot <path> [light|dark]` on the probe for UI preview diagnostics.

Publish all plugins with `tools/publish-plugin.ps1`. The package id is `bookmarks`; the source READMEs are copied into the package, so keep build instructions out of them.
