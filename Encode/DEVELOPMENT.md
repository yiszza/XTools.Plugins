# Encoding Converter Plugin — Developer Guide

This guide is for maintaining the Encoding Converter plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). See [../xtools-plugins-dev.md](../xtools-plugins-dev.md) for shared host contracts.

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry and handler | `EncodePlugin.cs` | Exposes the `convert` UI handler and matches candidate input. |
| Input parsing | `Services/EncodeInputParser.cs` | Recognizes mode/direction triggers, carries remaining text into the editor, and detects short encoded candidates when no prefix is present. |
| Codec engine | `Services/CodecService.cs` | Pure conversion for Base64, URL component, HEX, and Unicode escape modes in both directions. |
| Character sets | `Services/CharsetFactory.cs` | Maps UTF-8, UTF-16LE, GBK, and GB18030 to strict encoders/decoders and display names. |
| UI | `Views/EncodeView.awaui`, `Views/EncodeView.awaui.cs`, `Views/EncodeLayout.cs`, `Styles/Encode.css`, `Services/PluginStyles.cs` | `.awaui` markup, AwAUI node view/state logic, thin `ILayout` adapter, extracted CSS, and idempotent `AppStyleSheets` registration. |
| Contract | `XTools.Contracts` 2.0.0 | Uses AwAUI nodes and `ILayout.BuildNode()` so plugin components are not cached by the host window style table. |
| Localization | `../Encode.Localization` | Echoes-generated `Encode.Localization.Strings`. |

## Conversion contracts

- Base64, URL, and HEX operate on bytes; decoding uses the selected `CharsetKind`. Unicode mode operates on UTF-16 code units and supports surrogate pairs.
- Base64 accepts standard alphabet plus padding and ignores whitespace. URL mode encodes/decodes one percent-encoding layer for reserved characters. HEX accepts detectors only for explicit short candidates; decoding rejects malformed byte groups.
- `EncodeInputParser` chooses an explicit trigger first. Without one, only short, clearly structured Base64/URL/HEX/Unicode values enter decode mode; long arbitrary text should not be guessed.
- Changing input, mode, direction, or charset invalidates the prior result synchronously. Background conversions are cancelled when superseded.
- Decoded text containing NUL (`0x00`) sets the `HasNul` flag so the UI disables clipboard copy.

## Limits and threading

- `CodecLimits.ManualThresholdUtf8Bytes = 64 KiB`: normal edits above this threshold do not auto-run; the user must press Ctrl+Enter.
- `CodecLimits.MaxInputUtf8Bytes = 1 MiB`; `MaxOutputUtf8Bytes` and `MaxOutputChars` are 8 MiB.
- Normal edits debounce for 150 ms. Ctrl+Enter runs immediately. Conversion runs asynchronously and checks `CancellationToken`.
- Swap exchanges input/output and reverses direction when the current mode supports it.

## Build and verification

```powershell
dotnet build .\Encode\Encode.csproj -c Release
dotnet run --project .\tools\EncodeProbe\EncodeProbe.csproj -c Release
```

`EncodeProbe` covers parser detection, every codec mode/direction, all charsets, malformed input, cancellation, limit behavior, swap, UI state, and localization on AwAUI Headless (no Avalonia/Skia dependency). It supports `--screenshot <path> [light|dark] [width] [scale]`. Keep UI markup in `.awaui`, styles in `Styles/Encode.css`, and business logic in `EncodeView.awaui.cs`.

Publish with `tools/publish-plugin.ps1` (id `encode`).
