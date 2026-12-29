# IconPacks.Gallery Plugin — Developer Guide

This guide is for maintaining the IconPacks.Gallery plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). See [../xtools-plugins-dev.md](../xtools-plugins-dev.md) for host contracts and packaging rules.

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and handlers | `IconGalleryPlugin.cs` | Exposes `gallery` and `convert-shape-to-path` UI commands and creates fresh layouts. |
| Contract | `XTools.Contracts` 2.0.0 | Uses AwAUI `Node`/`ILayout.BuildNode()` and `ILayoutContext.ResolveThemeColor()`; host-owned AwAUI/Contracts/Echoes assemblies are not shipped in the plugin package. |
| Catalog and state | `Services/IconCatalogService.cs` | Wraps `IconPacks.Tags` catalog/search; manages favorites, recent exports, default export format, page size, and preview color in `IPluginStorage`. |
| Export formatting | `Services/IconExportFormats.cs` | Produces either SVG markup or Path data for the current preview color. |
| SVG preview | `Services/PathPreviewSvg.cs`, `Services/SvgViewBox.cs` | Parses and renders previews with AwAUI's built-in SVG decoder (`SvgDocument` + `ImageSource.FromSvg`) and preserves viewBox coordinates. UI glyphs use tight display-list bounds to match Avalonia's original `Stretch="Uniform"` sizing. No Skia/Svg.Skia dependency. |
| Plugin styles | `Styles/IconGallery.css`, `Styles/ConvertShapeToPath.css`, `Services/PluginStyles.cs` | All layout/color/state styles live in CSS classes. `AppStyleSheets.RegisterOrUpdate` registers the embedded stylesheet once under a stable source name, so hot reload does not accumulate styles or pin plugin `Component` types in the window style cache. |
| Native union | `Services/SvgUnionConverter.cs` | Calls bundled `svg_union.dll` (Windows x64) with the attached SVG file path. |
| Gallery UI | `Views/IconGalleryView.awaui`, `Views/IconGalleryView.awaui.cs`, `Views/IconGalleryLayout.cs`, `Views/IconGalleryItems.cs` | Markup lives in `.awaui`; state, filtering, paging, favorites, export, color swatches and keyboard handling live in `.awaui.cs`. `IconGalleryLayout` is a thin `ILayout` adapter whose `BuildNode()` renders plain nodes through the host `PluginLayoutHost`. |
| SVG-to-Path UI | `Views/ConvertShapeToPathView.awaui`, `Views/ConvertShapeToPathView.awaui.cs`, `Views/ConvertShapeToPathLayout.cs` | Markup in `.awaui`, attachment loading, side-by-side SVG/Path preview, copy and error recovery in `.awaui.cs`, with the same thin `ILayout` adapter. |
| Localization | `../IconPacks.Gallery.Localization` | Echoes-generated `IconPacks.Gallery.Localization.Strings`; culture-change subscriptions are released when each view is disposed. |

## UI and hot-reload rules

- Keep UI trees in `.awaui` files and business/state logic in the matching `.awaui.cs` file. Do not build element trees in plain `.cs` files.
- Put reusable visual declarations in `Styles/*.css` under the `ipg-`/`ipc-` prefixes. Prefer shared classes and host CSS tokens (`--xt-*`) over repeated inline styles.
- Layouts return plain nodes from `BuildNode()`. Do not mount plugin `Component` subclasses directly into the window: AwAUI's `UIRoot` style cache strongly references `ComponentType`, which prevents the collectible plugin load context from being collected on hot reload.
- Use `ILayoutContext.ResolveThemeColor("--xt-accent-ink", fallback)` when a generated SVG/image fill must follow the host light/dark theme; CSS handles colors for normal markup.
- Views must unsubscribe from shared `Echoes.TranslationProvider.OnCultureChanged` before any other disposal work, and dispose/cancel debounce cancellation sources defensively so layout disposal cannot leave static event roots behind.
- Styles are registered with a stable `sourceName` so reinstalling or reloading the plugin updates the same entry instead of appending new global sheets.

## Catalog and persistence

- Included packs are Feather, Fluent, Font Awesome, Heroicons, Ionic, Lucide, Material, Material Community, Remix, and Tabler. The catalog currently exposes more than 37,000 icons.
- Storage keys: `favorites.v1` (max 1000), `recents.v1` (max 100), `default_export_format`, `page_size`, and `preview_color`. Use `IconCatalogService` rather than writing keys directly.
- Search fields are Name + tag, Name, and Tag. Filtering is applied before paging; page-size choices are 120, 240, and 360.
- `Enter` in the gallery copies the currently selected export format; double-click does the same. Recording a copy updates recent icons and the default export format.
- `Ctrl+Enter` is not a special gallery shortcut; keep documentation synchronized with the actual `OnRootKeyDown` handler.

## SVG conversion rules

- The converter adds two zero-area path markers for an explicit root viewBox. The preview text and clipboard use the same marked path. Width and height alone only affect preview alignment.
- The converter loads the first existing `.svg` file in `LauncherInput.Items`. Without an attachment, the panel explains how to supply one through the launcher. Enter copies Path data.
- `svg_union` converts shapes and strokes to outlines and computes a boolean union. Unsupported features such as `mask`, `filter`, `<image>`, or `<text>` return an inline error while keeping the original preview.
- `svg_union` is paint-agnostic: every visible fill and stroke becomes geometry and all regions are unioned into one monochrome Path data string. Colors, gradients, patterns, and multi-color or multi-layer separation are not preserved; overlapping or nested shapes of different colors merge into the same union. If multi-color output is required, keep the original SVG or split the colors into separate layers; this converter does not emit multiple colored paths.
- Never leak temporary files or native handles on cancel, error, layout disposal, or plugin unload.
- The native library is Windows x64 only; publish it at the package root.

## Build, probe, and publish

`IconPacksGalleryProbe` loads the staged package under `plugins/iconpacks-gallery` and runs against AwAUI headless (no Avalonia or Skia), so publish first:

```powershell
powershell -ExecutionPolicy Bypass -File .IconPacks.Gallerypublish.ps1 -Configuration Release
dotnet run --project .	oolsIconPacksGalleryProbeIconPacksGalleryProbe.csproj -c Release
```

The probe also supports `--screenshot <path> <light|dark> <scenario>` (for example `default`, `rocket`, `pack`, `convert`). It references the host contracts via `XToolsContractsProject` (default `../../XTools/src/XTools.Contracts/XTools.Contracts.csproj`, overridable with `-p:XToolsContractsProject=...`).

`IconPacks.Gallery/publish.ps1` uses an explicit whitelist: entry/localization assemblies, `IconPacks.Gallery.deps.json`, `svg_union.dll`, all 11 private `IconPacks.*` dependencies, manifest, icons, and READMEs. Host-owned assemblies (`XTools.Contracts`, `AwAUI*`, `AwA.Arc*`, `Echoes*`), symbols, runtime configs, and `DEVELOPMENT.md` are excluded. A complete release package contains 20 files (about 82.65 MB).
