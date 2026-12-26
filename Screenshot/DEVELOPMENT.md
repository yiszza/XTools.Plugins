# Screenshot Tools Plugin — Developer Guide

This guide is for maintaining the integrated Screenshot Tools plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). Shared host contracts and packaging rules are in [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry, settings, handlers | `ScreenshotPlugin.cs` | Creates the OCR engine, translation pool, and capture service; exposes the settings page and `capture`, `quick`, `long`, `recent`, `recognize`, `capture-ocr`, `translate`, and `capture-translate`. |
| Service orchestration | `Services/ScreenshotService.cs`, `Services/ShotMode.cs` | Coordinates hide/capture timing, overlays, long capture, result windows, OCR/translation flows, and disposal. |
| Screen capture and editing | `Capture/*`, `Views/RegionOverlayWindow*`, `MaskAnnotationWindow*`, `AnnotationToolbar*`, `AnnotationView*` | Desktop/window capture, region selection, annotations, PNG encode/crop, clipboard image output, scrolling stitch, and recent-shot lookup. |
| OCR | `Ocr/*` | PP-OCRv6 model selection/lazy loading, image decoding, row/line models, reading order, text merging, and cleanup. |
| Translation | `Translation/*`, `Providers/CoreProviders.cs`, `Providers/CommunityProviders.cs` | Language catalog/detection, input parsing, provider implementations, chunking, ordered provider pool, timeout/error handling. |
| OCR/translation views | `Views/Ocr*`, `Translate*`, `TextInputWindow*` | Editable OCR panels, result windows, translation panels, provider/retry states, and clipboard actions. |
| Settings and theme | `Views/ScreenshotSettingsLayout.cs`, `OcrPalette.cs`, `ToolbarIcon.cs` | Save folder, OCR tier, default target language, provider reorder/enable controls, and theme tokens. |
| Localization | `../Screenshot.Localization` | Echoes-generated `Screenshot.Localization.Strings`. |

## Capture and annotation contracts

- Action handlers for region/fullscreen/long capture return `CommandAction.Hide` or start asynchronously after the host hides the launcher. Do not capture before the hide settles (`HideSettleMilliseconds = 320`).
- `ShotMode` drives region, fullscreen, and long capture. Region/fullscreen images open the annotation editor; edit operations stay in memory until Save (PNG) or Confirm (clipboard image).
- Annotation tools cover rectangle, ellipse, arrow, pen, text, and mosaic, with color/thickness selection, single-step undo, and clear. `AnnotationRenderer` must produce opaque, correctly scaled output on high-DPI displays.
- `ImageCodec` handles PNG encode/decode and clamped cropping. `ImageSavePicker` saves only PNG and returns `null` on cancel; cancel must leave the annotation window intact.
- `ClipboardImage` writes both CF_DIB and registered PNG clipboard formats with retry handling for transient clipboard locks. `ClipboardText` sets Unicode text and sends paste to the target window where supported.
- Scrolling capture uses `ScrollStitcher` (`DefaultMaxHeight = 24000`, 24 sample buckets). Do not stitch during UI blocking; poll approximately every 120 ms and stop cleanly on cancel, finish, or plugin disposal.
- `ShotStore` defaults to `%USERPROFILE%\Pictures\XTools Screenshots` and lists at most 10 recent files. Custom save folders come from storage key `saveDirectory`.

## OCR contracts

- Three PP-OCRv6 bundles are supported: `tiny` (default, Fast), `small` (Balanced), and `medium` (Accurate). The model ID is stored under `ocr.model`.
- Only Tiny ships with the engine. Startup validates the saved tier locally, falling back to Tiny without changing the preference. The first recognition loads the restored tier.
- All three pickers use `OcrModelDialog`. Ask before downloading, then validate and load the new provider before committing a switch. Keep the active model if a request fails or is canceled.
- Small and Medium are cached under `DataDirectory/ocr-models/<tier>/<version>`. When changing NuGet versions, verify the pinned DLL size, SHA-256, entry path, provider API and dependencies in `OcrModelPackage` and `OcrEngine`.
- `OcrEngine` limits detector side length to 1500 and supports image files, in-memory images, and clipboard images. It must never upload images.
- Output uses `OcrDocument`/rows/lines and `ReadingOrder`/`TextMerger` to produce editable text and a retained preview. Cancellation and layout disposal must cancel recognition promptly.
- Verify both Chinese and English text, rotated/reading-order samples, empty images, small text, and repeated model switching.

## Translation contracts

- `LanguageCatalog` exposes 20 target languages plus `auto`; `zh-Hans` and `zh-Hant` remain distinct. Source/target options are BCP-47-style codes, with language detection handled locally.
- `TranslationPool` persists the ordered, enabled provider list under `translation.enabled`; the target language is stored under `translation.target` by the settings page. The first enabled provider is the default.
- There are 20 keyless providers across `CoreProviders.cs` and `CommunityProviders.cs`. Each provider reports capability limits and typed errors (unsupported language, timeout, empty/unexpected response, quota).
- Do not automatically cascade a failed request through remaining providers. The UI offers Retry or an explicit provider switch after failure.
- `TranslationPool.MaxInputLength` is 5000 characters. Chunking must preserve sentence boundaries where possible and handle provider-specific limits.
- Only text explicitly submitted to translation is sent to the selected provider. Never send image bytes, clipboard contents, or unrelated OCR data.

## Settings and storage keys

| Key | Purpose | Default |
| --- | --- | --- |
| `saveDirectory` | Screenshot save folder | `Pictures\XTools Screenshots` when absent/empty |
| `ocr.model` | PP-OCRv6 tier | `tiny` |
| `translation.target` | Default target language for new panels | selected in settings |
| `translation.enabled` | Comma-separated ordered enabled provider IDs | provider defaults |

Settings save automatically (path edits use a short debounce). If all translation providers are disabled, capture and OCR remain functional.

## Build and verification

```powershell
dotnet build .\Screenshot\Screenshot.csproj -c Release
dotnet run --project .\tools\ScreenshotSettingsProbe\ScreenshotSettingsProbe.csproj -c Release
dotnet run --project .\tools\OcrProbe\OcrProbe.csproj -c Release -- --models <path-to-sample-image>
```

- `ScreenshotSettingsProbe` checks settings persistence, localization switching, provider ordering/state, OCR/translation layout disposal, and UI state. Append `-- --download-models` to its command to test a confirmed Small download, restart and offline cache reuse.
- `OcrProbe --models <image>` downloads missing tiers from NuGet into the probe cache, exercises Tiny, Small, and Medium on the same image, then reloads Tiny. Pass an explicit sample path; the default path in the file is machine-specific.
- Use `--variants <out-dir> <preview-image>` only for visual layout prototyping; it does not validate OCR.

Publish with `tools/publish-plugin.ps1` (id `screenshot`). The package must retain the OCR engine, shared OCR dependencies and Tiny only (exclude Small and Medium), localization, icons, manifest, and READMEs while excluding host-owned Avalonia/Skia/contracts assemblies and runtime configs. Run a real interactive check for region capture, clipboard image, long capture, OCR, translation, multi-monitor/DPI, cancellation, and plugin disable/unload.
