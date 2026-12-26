# Timestamp Tools Plugin — Developer Guide

This guide is for maintaining the Timestamp Tools plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). Shared host contracts are in [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

The plugin is intentionally compact and lives in `TimestampPlugin.cs`:

| Type | Responsibility |
| --- | --- |
| `TimestampPlugin` | Registers the `convert` and `now` result commands and disposes the context reference. |
| `ConvertHandler` | `IResultsCommandHandler` + `IInputMatcher`; strips recognized command prefixes, guards direct matching, and returns local, UTC, seconds, and milliseconds results. |
| `NowHandler` | Returns current Unix seconds and milliseconds results; either result copies on activation. |
| `TimestampParser` | Parses 10-digit seconds, 13-digit milliseconds, or local date-time text; formats local/UTC strings and epoch values. |

## Parsing and matching contracts

- Unix timestamps are recognized only as exactly 10 digits (seconds) or 13 digits (milliseconds), parsed with invariant culture. Out-of-range `DateTimeOffset` conversion returns a localized error result.
- Date-time strings are parsed using current-culture `DateTimeOffset.TryParse(..., DateTimeStyles.AssumeLocal)`, then invariant culture as fallback. Results use `yyyy-MM-dd HH:mm:ss`; local format uses current culture while UTC format is invariant.
- `ConvertHandler.CanMatch` deliberately requires either a 10/13-digit numeric value or a date-shaped string with year digits and consistent `-`/`/` separators. Do not broaden this to arbitrary text, because that would make the command a fallback for unrelated search queries.
- `NormalizeInput` strips command prefixes only when followed by whitespace or end-of-input.
- Activation re-parses the normalized input instead of trusting cached query state, so stale result IDs cannot return outdated values.
- The plugin has no persistence, network access, background work, or cancellation-sensitive I/O; it only checks `CommandContext.CancellationToken` at entry.

## Build and verification

No standalone probe or unit-test project currently exists. Build and verify with the host:

```powershell
dotnet build .\Timestamp\Timestamp.csproj -c Release
```

Manual checks should cover:

- 10-digit and 13-digit numeric input, including zero and boundary values.
- Out-of-range numeric input and empty input error hints.
- Date-time strings with `-` and `/`, locale-specific formats, and local time-zone offsets.
- Prefix stripping with trailing arguments and raw date/timestamp matching.
- Copy activation for every result and for both `now` results.
- Chinese/English locale switching and unchanged behavior with no network or filesystem access.

Publish with `tools/publish-plugin.ps1` (id `timestamp`).
