# Todo & Reminders Plugin — Developer Guide

This guide is for maintaining the Todo & Reminders plugin. User documentation is in [README.md](README.md) and [README.zh.md](README.zh.md). Shared host contracts are in [../xtools-plugins-dev.md](../xtools-plugins-dev.md).

## Architecture

| Area | Files | Responsibility |
| --- | --- | --- |
| Entry | `TodoPlugin.cs` | Creates the store, time provider, and reminder scheduler; exposes the `tasks` UI handler and disposes resources in order. |
| Data model and store | `Services/TodoModels.cs`, `Services/TodoStore.cs` | Task records, serialized mutations, schema validation, backup/quarantine recovery, read-only health modes, and UTC persistence. |
| Draft parsing | `Services/DraftParser.cs` | Extracts launcher keyword/draft text and parses title plus optional reminder tokens for new and edited tasks. |
| Reminder scheduling | `Services/ReminderScheduler.cs` | Observes UTC due times, shows due cards through `IReminderNotifier`, merges missed reminders, retries persistence, and marks notified state. |
| UI | `Views/TodoLayout.cs`, `TodoRowControl*`, `TodoEmptyState*`, `ReminderWindow*`, `ReminderCardControl*`, `TodoPalette.cs` | Active/Today/Completed tabs, filter, add/edit rows, delete confirmation, banner states, and topmost lower-right reminder window. |
| Notification adapter | `Views/AvaloniaReminderNotifier.cs` | Hosts `ReminderWindow` on the Avalonia dispatcher and manages its positioning/lifetime. |
| Localization | `../Todo.Localization` | Echoes-generated `Todo.Localization.Strings`. |

## Persistence and recovery

- Data directory file: `todos.v1.json`; schema version `1`; backup: `todos.v1.json.bak`.
- Writes are serialized and committed atomically. Maintain a valid backup of the previous version before replacing the main file.
- On load: corrupt or structurally invalid main data is quarantined; a valid backup is restored automatically if present. If no valid backup exists, cannot quarantine, or the file version is newer than supported, enter a read-only health state and refuse writes instead of overwriting user data.
- Times are stored as UTC ISO 8601 instants. UI converts to/from local time using `TimeProvider`/`TimeZoneInfo`.
- Title length is capped at 200 characters. Empty titles and invalid state transitions must throw typed store errors, not partially mutate memory.
- Mutations use per-item concurrency checks/stale IDs so editing a task changed or deleted elsewhere fails cleanly and the UI refreshes.

## Draft and reminder syntax

- Launcher prefixes: `todo`, `task`, `tasks`, `reminder`, `reminders`, `待办`, `提醒`, `待办事项`, `任务`, `清单`. Prefix must be followed by whitespace or end-of-input.
- A reminder token must be at the end, separated by whitespace, and begin with `@`. Tokens inside text (for example `a@b.com`) remain part of the title.
- Supported forms: `@HH:mm` (next occurrence, rolling to tomorrow when today's time has passed), `@+Nm` with `1..10080` minutes, `@今天 HH:mm`, `@明天 HH:mm`, and `@YYYY-MM-DD HH:mm`.
- Time uses 24-hour `HH:mm` with one- or two-digit hours; explicit dates use `YYYY-MM-DD`. Past times are rejected (`@今天` rejects past today; explicit dates reject past instants).
- Convert local reminders through `TimeZoneInfo`: reject invalid DST gap times and ambiguous DST overlap times rather than choosing silently.
- Relative reminders store the minute offset before saving and resolve against the actual save time.

## Scheduler and reminder window

- Scheduling uses `TimeProvider` so tests can control UTC/local time.
- When due, show one consolidated reminder card for all due items. The card stays topmost in the lower-right corner and does not steal focus.
- Card actions: Complete marks tasks completed; In 10 minutes sets each due reminder to current UTC + 10 minutes and clears the notified flag; Close marks the reminder seen without completing the task.
- Missed reminders after plugin load are merged and shown again. Persist notified state carefully: a failed write must not cause duplicate notifications in the same session, and should retry safely.
- Reminders are one-time only and run only while XTools is running; there are no recurring rules, OS scheduled tasks, or background processes.

## UI behavior

- Tabs: Active, Today, Completed, each with a count; title filtering applies within the selected view.
- Top row adds a task with optional date/time; empty date+time means no reminder. Edit mode validates the same fields and supports removing a reminder.
- Completing, restoring, editing, and deleting update the store and refresh the list. Delete requires a second confirmation.
- A read-only health banner disables write actions and explains how to repair/move the data file, with a Reload button.
- Keep dark/light Fluent theme tokens and narrow-width behavior consistent with other XTools plugins.

## Build and verification

```powershell
dotnet build .\Todo\Todo.csproj -c Release
dotnet run --project .\tools\TodoProbe\TodoProbe.csproj -c Release
```

`TodoProbe` covers CRUD, state transitions, concurrency/stale IDs, write failures, corruption/backup recovery, draft parsing (including DST and email-like titles), scheduler timing/deduplication/snooze/downtime catch-up, persistence failures, lifecycle unload, and real Avalonia UI states. `--screenshots <dir>` renders dark/light, narrow-width, and 125% scaling UI previews.

Publish with `tools/publish-plugin.ps1` (id `todo`).
