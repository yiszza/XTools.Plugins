# JSON Editor Plugin — Developer Guide

This guide is for maintaining the JSON Editor plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). Shared host contracts are in [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and handler | `JsonPlugin.cs` | Exposes the `edit` UI command and matches raw JSON or trigger-prefixed JSON via `JsonInput`. |
| Input detection | `Services/JsonInput.cs` | Decides whether launcher text should open the editor and extracts the JSON payload. |
| Formatting and validation | `Services/JsonFormatter.cs` | Strict `System.Text.Json` document parsing, pretty/compact output, error classification, size limits, and disposable parsed-document ownership. |
| Tree model | `Services/JsonTree.cs` | Lazily builds container children and paged tree nodes for arrays/objects. |
| UI | `Views/JsonLayout.cs`, `JsonEditorView.axaml.cs`, `JsonTreePanel.cs`, row/load-more controls, `JsonPalette.cs` | Text/tree toggle, editor, output pane, error navigation, paging, and theme resources. |
| Localization | `../Json.Localization` | Echoes-generated `Json.Localization.Strings`. |

## Validation and formatting contracts

- Strict JSON only: one root value, no comments, no trailing commas, maximum depth 128. Invalid input returns a `JsonFormatResult` with error kind, line, column, and character offset; no previous valid output may remain copyable.
- Pretty formatting uses two-space indentation. Compact mode produces minified JSON.
- `JsonFormatter` owns a parsed document when tree support is needed. Dispose it promptly when input changes, tree mode is unavailable, or the layout closes.
- Superseded background formatting must be cancelled. Never let an older result overwrite newer input.

## Limits

| Constant | Value | Effect |
| --- | --- | --- |
| `MaxInputBytes` | 2 MiB | Larger input is rejected. |
| `ManualThresholdBytes` | 256 KiB | Above this, live preview stops and tree mode is disabled; formatting/minifying runs only on explicit shortcut. |
| `MaxFormattedBytes` | 8 MiB | Formatted/minified output above this fails with an output-too-large error. |
| `MaxDepth` | 128 | Deeper JSON is rejected. |

## Input and shortcuts

- Ctrl+Enter formats immediately; Ctrl+Shift+Enter minifies immediately; Ctrl+Z remains the text editor's native undo.
- The tree loads children in pages; loading a page must not rebuild the full tree synchronously.
- Error selection moves the editor caret to the offending character and restores focus.

## Build and verification

```powershell
dotnet build .\Json\Json.csproj -c Release
dotnet run --project .\tools\JsonProbe\JsonProbe.csproj -c Release
```

`JsonProbe` covers collectible load/unload, strict validation, errors and offsets, depth/size boundaries, cancellation, pretty/compact output, tree paging, UI interaction, and clipboard copy gating.

Publish with `tools/publish-plugin.ps1` (id `json-editor`).
