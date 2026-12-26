# IconPacks.Gallery Plugin — Developer Guide

This guide is for maintaining the IconPacks.Gallery plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). See [../xtools-plugins-dev.md](../xtools-plugins-dev.md) for host contracts and packaging rules.

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and handlers | `IconGalleryPlugin.cs` | Exposes `gallery` and `convert-shape-to-path` UI commands and creates fresh layouts. |
| Catalog and state | `Services/IconCatalogService.cs` | Wraps `IconPacks.Tags` catalog/search; manages favorites, recent exports, default export format, page size, and preview color in `IPluginStorage`. |
| Export formatting | `Services/IconExportFormats.cs` | Produces either SVG markup or Path data for the current preview color. |
| SVG preview | `Services/SvgPreviewRenderer.cs`, `Services/SvgViewBox.cs` | Renders original and converted SVG previews using the host Skia/Svg.Skia pipeline and preserves viewBox coordinates. |
| Native union | `Services/SvgUnionConverter.cs` | Calls bundled `svg_union.dll` (Windows x64) with the attached SVG file path. |
| Gallery UI | `Views/IconGalleryLayout.axaml*`, `IconGalleryItems.cs` | Pack/variant/field filters, All/Favorites/Recent modes, paging, selection, details, color swatches, and keyboard navigation. |
| SVG-to-Path UI | `Views/ConvertShapeToPathLayout.axaml.cs`, `Views/PathDataPreviewControl.cs` | Launcher attachment loading, side-by-side preview, and Path copy. |
| Localization | `../IconPacks.Gallery.Localization` | Echoes-generated `IconPacks.Gallery.Localization.Strings`. |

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

`IconPacksGalleryProbe` loads the staged package under `plugins/iconpacks-gallery`, so publish first:

```powershell
powershell -ExecutionPolicy Bypass -File .\IconPacks.Gallery\publish.ps1
dotnet build .\IconPacks.Gallery\IconPacks.Gallery.csproj -c Release
dotnet run --project .\tools\IconPacksGalleryProbe\IconPacksGalleryProbe.csproj -c Release
```

`IconPacks.Gallery/publish.ps1` uses an explicit whitelist: entry/localization assemblies, `svg_union.dll`, all `IconPacks.*` dependencies, manifest, icons, and READMEs. Keep host-owned assemblies, symbols, runtime configs, and `DEVELOPMENT.md` out of the package. The probe supports `--screenshot <path> [light|dark] [scenario]`.
