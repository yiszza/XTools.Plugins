# Developing XTools plugins

> **AwAUI branch:** This archived example targets contract v1 and Avalonia. For the current contract v2 APIs, use `xtools-plugins-dev.md` in the sibling XTools checkout on `experiment/awaui`. See [local acceptance checks](README.md#本地验收) and [the shared layout implementation](Shared/PluginLayout.cs) for this library.

[User guide](https://github.com/yiszza/XTools/blob/master/README.md) · [Contributor guide](https://github.com/yiszza/XTools/blob/master/AGENT.md) · [XTools.Contracts on NuGet](https://www.nuget.org/packages/XTools.Contracts/)

This guide builds **Quick Note**, a plugin that copies a saved line of text. The same command works from search and from a global hotkey. Its settings page lets the user edit the line without rebuilding the plugin.

- [Build and install Quick Note](#build-and-install-quick-note)
- [Internationalization with Echoes](#internationalization-with-echoes)
- [Settings pages](#settings-pages)
- [Command hotkeys](#command-hotkeys)
- [Manifest reference](#manifest-reference)
- [Matching and command handlers](#matching-and-command-handlers)
- [Launcher layouts](#launcher-layouts)
- [Lifecycle and distribution](#lifecycle-and-distribution)
- [Troubleshooting](#troubleshooting)

## Build and install Quick Note

Use the .NET 11 SDK and PowerShell on Windows x64. Install XTools to test the finished plugin. NuGet supplies the development libraries, so you can build Quick Note without checking out the XTools repository.

### Create a standalone project

Open PowerShell in a folder outside the XTools source tree. Create the project directory and keep this session open for the build steps.

```powershell
New-Item -ItemType Directory -Path .\QuickNote | Out-Null
Set-Location .\QuickNote
New-Item -ItemType Directory -Path .\Translations | Out-Null
```

Save the next five files as UTF-8. The project file declares all NuGet dependencies. If you already have a .NET 11 class library, you can add the contracts with `dotnet add package XTools.Contracts --version 1.0.1` and use the package settings below.

### QuickNote.csproj

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableDynamicLoading>true</EnableDynamicLoading>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="XTools.Contracts" Version="1.0.1" ExcludeAssets="runtime" PrivateAssets="all" />
    <PackageReference Include="Avalonia" Version="12.2.1" ExcludeAssets="runtime" PrivateAssets="all" />
    <PackageReference Include="Echoes" Version="0.5.0" ExcludeAssets="runtime" PrivateAssets="all" />
    <PackageReference Include="Echoes.Generator" Version="0.5.0" ExcludeAssets="runtime" PrivateAssets="all" />
    <EmbeddedResource Include="Translations\*.toml" />
    <AdditionalFiles Include="Translations\quick-note.toml" />
    <None Update="plugin.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

The project name sets the entry assembly name to `QuickNote.dll`. XTools supplies `XTools.Contracts`, Avalonia and Echoes at runtime. `ExcludeAssets="runtime"` keeps their runtime assets out of the plugin output. `PrivateAssets="all"` keeps the references private to this project. `Echoes.Generator` runs during the build.

For a simple action that uses neither controls nor translations, keep only the `XTools.Contracts` package reference and omit the translation resources and files. See the [minimal greeting plugin](https://www.nuget.org/packages/XTools.Contracts/).

### plugin.json

Set `contractVersion` to the `XTools.Contracts` version used to build the plugin. Quick Note uses `1.0.1`. The separate `version` field tracks your own plugin releases and starts at `1.0.0` here.

```json
{
  "schemaVersion": 1,
  "contractVersion": "1.0.1",
  "id": "quick-note",
  "name": "Quick Note",
  "description": "Copy a line of text configured in Settings.",
  "tags": ["Clipboard", "Text"],
  "locales": {
    "zh": {
      "name": "快捷便签",
      "description": "复制在设置中保存的一行文字。",
      "tags": ["剪贴板", "文本"]
    }
  },
  "version": "1.0.0",
  "entryAssembly": "QuickNote.dll",
  "entryType": "QuickNote.NotePlugin",
  "commands": [
    {
      "id": "copy",
      "name": "Copy my note",
      "description": "Copy the saved note to the clipboard.",
      "locales": {
        "zh": {
          "name": "复制便签",
          "description": "把保存的便签复制到剪贴板。",
          "keywords": ["常用语", "短句", "快捷文本", "模板", "摘录"]
        }
      },
      "returnType": "action",
      "hotkey": "Ctrl+Alt+Shift+N",
      "match": {
        "inputTypes": ["text"],
        "keywords": ["qnote", "note", "snippet", "phrase", "template"]
      }
    }
  ]
}
```

### Translations/quick-note.toml

Define every key in English in the unsuffixed file. The generator reads this file to create `QuickNote.Localization.Strings`.

```toml
[echoes_config]
generated_class_name = "Strings"
generated_namespace = "QuickNote.Localization"

[translations]
editor_label = "Text to copy"
save = "Save"
empty_note = "Enter a line of text."
saved = "Saved"
default_note = "Follow up tomorrow"
```

### Translations/quick-note_zh.toml

Put only translated keys in the localized file. The sample leaves `default_note` out to demonstrate English fallback before the first save.

```toml
editor_label = "要复制的文字"
save = "保存"
empty_note = "请输入一行文字。"
saved = "已保存"
```

### NotePlugin.cs

```csharp
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using QuickNote.Localization;
using XTools.Contracts;

namespace QuickNote;

public sealed class NotePlugin : IPlugin, IActionCommandHandler
{
    private const string Key = "note";
    private static string DefaultNote => Strings.default_note.CurrentValue;
    private IPluginStorage _storage = null!;

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _storage = context.Storage;
        return Task.CompletedTask;
    }

    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers() =>
        new Dictionary<string, ICommandHandler> { ["copy"] = this };

    public ILayout GetSettingsPage() => new NoteSettings(_storage);

    public Task<CommandAction> ExecuteAsync(CommandContext context, LauncherInput input) =>
        Task.FromResult<CommandAction>(
            new CommandAction.CopyText(_storage.Get(Key) ?? DefaultNote));

    public bool PreserveLauncherOnHotkey => true;

    public Task<CommandAction> ExecuteHotkeyAsync(CommandContext context, LauncherInput input)
    {
        context.Plugin.Log.Debug("Quick Note activated by hotkey");
        return ExecuteAsync(context, input);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class NoteSettings : ILayout
    {
        private readonly IPluginStorage _storage;
        private readonly TextBox _editor = new();
        private readonly Button _save = new();
        private readonly IDisposable _labelBinding;
        private readonly IDisposable _saveBinding;
        private readonly TextBlock _status = new();

        public NoteSettings(IPluginStorage storage)
        {
            _storage = storage;
            _editor.Text = storage.Get(Key) ?? DefaultNote;
            var label = new TextBlock();
            _labelBinding = label.Bind(TextBlock.TextProperty, Strings.editor_label.Value);
            _saveBinding = _save.Bind(Button.ContentProperty, Strings.save.Value);
            _save.Click += Save;
            Root = new StackPanel
            {
                Spacing = 12,
                Children = { label, _editor, _save, _status }
            };
        }

        public Control Root { get; }
        public string? SearchBoxPlaceholder => null;

        private void Save(object? sender, RoutedEventArgs args)
        {
            var text = _editor.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                _status.Text = Strings.empty_note.CurrentValue;
                return;
            }
            _storage.Set(Key, text);
            _status.Text = Strings.saved.CurrentValue;
        }

        public ValueTask DisposeAsync()
        {
            _save.Click -= Save;
            _labelBinding.Dispose();
            _saveBinding.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
```

### Package the example

Run these commands from `QuickNote`. NuGet restores the packages listed in `QuickNote.csproj`. The script copies the three files XTools needs into a new folder and prints its full path.

```powershell
$ErrorActionPreference = 'Stop'
dotnet restore .\QuickNote.csproj
if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed' }
dotnet build .\QuickNote.csproj -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw 'Quick Note build failed' }
$build = '.\bin\Release\net11.0'
$package = Join-Path $PWD ('artifacts\quick-note-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $package | Out-Null
'plugin.json', 'QuickNote.dll', 'QuickNote.deps.json' | ForEach-Object {
    Copy-Item -LiteralPath (Join-Path $build $_) -Destination $package
}
$package
```

Quick Note embeds its translations in `QuickNote.dll`. Leave `XTools.Contracts.dll`, Avalonia, Echoes and the generator out of the installation folder. If your plugin uses private runtime dependencies, include those files as described under [Lifecycle and distribution](#lifecycle-and-distribution).

### Verify the installed plugin

1. Open **Settings → Installed extensions → Install from folder**. Select the printed folder and confirm the name and version.
2. Open **Quick Note → Settings**. Enter `Review the draft`, click **Save**, leave the details page and reopen it. The editor should still contain that line.
3. Search for `qnote`, select **Copy my note** and press **Enter**. Paste into a scratch editor. The clipboard should contain `Review the draft`.
4. With the launcher hidden, press **Ctrl+Alt+Shift+N** and paste again. The same text should be available without the launcher opening. This replaces the current clipboard contents.
5. In **Global hotkeys**, change the binding, remove it, then restore its default. Check the effective shortcut after each change. If Windows rejects the default, assign a free combination.
6. Reload the plugin and check the saved text again. Rebuilding the source does not update the installed copy. Reinstall the rebuilt package to test code changes.
7. Follow the [localization checks](#verify-language-switching) to verify both the manifest and the settings page.

## Internationalization with Echoes

Use the same two sources of localized text as the host. **Echoes** supplies strings owned by the running plugin, including labels, placeholders, result subtitles and validation messages. **The manifest** supplies metadata that XTools can read before it loads the assembly, including names, descriptions and tags. Keep the fallback in English in both places.

### Name translation files by plugin ID

Use the exact lowercase `id` from `plugin.json` as the filename stem. The English fallback is `{plugin-id}.toml`. Each translation is `{plugin-id}_{locale}.toml`. Separate the ID and locale with an underscore. Use a hyphen within a regional locale, for example `zh-CN`.

| Display name | Manifest ID | English fallback | Chinese | Optional regional override |
| --- | --- | --- | --- | --- |
| Test | `test` | `test.toml` | `test_zh.toml` | `test_zh-CN.toml` |
| Quick Note | `quick-note` | `quick-note.toml` | `quick-note_zh.toml` | `quick-note_zh-CN.toml` |

Keep the stem stable when a display name changes. It also distinguishes one plugin's resources from another's in the shared Echoes provider. Put English in the unsuffixed file. A file such as `test_en.toml` cannot serve as the invariant fallback.

For `zh-CN`, Echoes resolves **each key** in this order.

1. `test_zh-CN.toml` for regional wording, if present.
2. `test_zh.toml` for general Chinese.
3. `test.toml` for the English fallback.

The host's [language resolver](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Settings/AppLanguages.cs) currently selects `en-US` or `zh-CN`. Adding another suffix supplies translations for that locale without changing the languages offered in General.

### Generate and use strings

The [host localization project](https://github.com/yiszza/XTools/blob/master/src/XTools.Localization/XTools.Localization.csproj) embeds all translation files and passes only the invariant file to `Echoes.Generator`. Apply the same pattern in [QuickNote.csproj](#quicknotecsproj).

- Put `[echoes_config]` and `[translations]` in the base file. Give the generated `Strings` class a plugin-specific namespace and declare all keys there.
- Put translated keys directly at the top level of each suffixed TOML file. Omit untranslated keys to allow fallback. Keep placeholder numbers consistent across languages.
- Package the assembly that embeds the TOML files. Use the host's Echoes runtime so [LocalizationHost](https://github.com/yiszza/XTools/blob/master/src/XTools/Platform/LocalizationHost.cs) controls the shared culture. Keep `TranslationProvider.SetCulture` in the host.
- Read `Strings.saved.CurrentValue` when an event needs a string. It is a snapshot. For controls that stay on screen, bind to `Strings.save.Value` as in [NotePlugin.cs](#noteplugincs) and dispose the bindings with the layout. A language change should leave user-entered data intact.

For Avalonia XAML, follow the host's project split. Generate `Strings` in a separate localization class library, reference that library from the UI project and include its DLL in the plugin package. Reference `Echoes.Avalonia` version `0.5.0` in the UI project with `ExcludeAssets="runtime"` and `PrivateAssets="all"`. The following fragment assumes the localization assembly is named `QuickNote.Localization`.

```xml
<TextBlock xmlns="https://github.com/avaloniaui"
           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
           xmlns:echoes="using:Echoes"
           xmlns:l="clr-namespace:QuickNote.Localization;assembly=QuickNote.Localization"
           Text="{echoes:Translate {x:Static l:Strings.editor_label}}" />
```

### Localize the manifest

Write the base names and descriptions in English. Use plugin `tags` to categorize the extension and command `keywords` to make its commands searchable. The [complete manifest](#pluginjson) shows where each field belongs.

| Scope | English fields | Chinese overrides |
| --- | --- | --- |
| Plugin | `name`, `description`, `tags` | `locales.zh.name`, `locales.zh.description`, `locales.zh.tags` |
| First command | `commands[0].name`, `commands[0].description`, `commands[0].match.keywords` | `commands[0].locales.zh.name`, `commands[0].locales.zh.description`, `commands[0].locales.zh.keywords` |

[ManifestLocalization](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Manifest/ManifestLocalization.cs) resolves display fields independently by exact culture, two-letter language and then the base field. A plugin can take its name from `zh-CN`, its description from `zh` and its tags from English. A translated plugin tag list replaces the base list for display. Plugin tags do not participate in command matching.

### Search by localized keywords

Each command can have **five base keywords plus five keywords per locale**. The [search index](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Search/CommandIndex.cs) combines the base list with one active translation for a maximum of **ten distinct keywords**.

1. Put up to five English keywords in `match.keywords`. These remain searchable in every language.
2. Put up to five additional keywords directly in each `locales.<locale>.keywords` array. A locale can contain just keywords. Keep IDs, hotkeys and input filters outside `locales`.
3. For `zh-CN`, the host uses the first nonempty keyword list from `zh-CN` and then `zh`. If neither has keywords, the base list alone is active. Switching languages rebuilds the index.

The [validator](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Manifest/ManifestValidator.cs) trims entries, skips blanks and removes case-insensitive duplicates within each list. It keeps the first five distinct keywords and warns about excess entries. Duplicates across the two selected lists are indexed once. Keywords support the same pinyin and initials matching as other indexed terms. The original first base keyword still seeds a results command launched by hotkey.

### Verify language switching

1. Install the sample with a fresh profile. In English, check the plugin and command names against the base fields. Open the settings page and confirm the default text matches `default_note`.
2. Switch to Chinese in **Settings → General**. Check the localized plugin name, command name and settings labels. Before saving a custom value, reopen the page to confirm the omitted key falls back to the English default note.
3. Submit an empty note to check the localized validation message. Save a nonempty note, switch languages and reopen the page. Your saved text should be unchanged.
4. With Chinese selected, search separately for `snippet`, `常用语` and `cyy`. All three should find Quick Note. Switch back to English and verify that `snippet` still works while the Chinese-only keyword `常用语` no longer matches.
5. Reload the plugin and repeat the language switch. If controls stay in the previous language, check the binding lifetime, embedded filenames and package contents for a private copy of Echoes.

## Settings pages

### How the host discovers a page

The default [IPlugin.GetSettingsPage](https://github.com/yiszza/XTools/blob/master/src/XTools.Contracts/Plugin.cs) returns `null`. To expose settings, implement that method on the plugin class. No manifest field or separate command is required. [PluginManager](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Plugins/PluginManager.cs) checks the interface mapping of a **loaded** plugin to decide whether to show Settings. It does not construct a preview to make this decision.

[Installed extensions](https://github.com/yiszza/XTools/blob/master/src/XTools/Views/Settings/ExtensionsPage.axaml.cs) can open the settings session as soon as the user enters the details view, even while the overview tab is selected. Construct the controls quickly. Defer expensive work and avoid changing persistent state simply because the page opened.

| Concern | Settings page | Launcher command |
| --- | --- | --- |
| Entry point | `IPlugin.GetSettingsPage()` | `IUiCommandHandler.CreateLayout(context, input)` |
| State | Read the plugin context saved during initialization | Use the supplied `ILayoutContext` and `LauncherInput` |
| Container | A settings panel with its own scrolling and navigation | A layout inside the launcher |
| Completion | Save edits in the page. The host controls navigation | Call `context.Close(action)` or let the user press Esc |
| Lifetime | Ends when the host releases the settings session | Ends when the launcher closes the layout |

Both paths return [ILayout](https://github.com/yiszza/XTools/blob/master/src/XTools.Contracts/Layout.cs). Create a fresh layout on every call. Its `Root` must be an unattached Avalonia `Control`. [PluginSettingsSession](https://github.com/yiszza/XTools/blob/master/src/XTools/Views/Settings/PluginSettingsWindow.axaml.cs) rejects a `TopLevel` such as a window, a null root or a control with an existing parent. An override that returns `null` can still expose the button and then show an unavailable page.

### Persisting edits

Quick Note reads the value when constructing the editor and again when executing the command. This keeps the next invocation in sync with the last save without storing a reference to the page. Closing the page discards unsaved edits. Choose explicit Save or immediate updates according to the cost and frequency of each change.

- `IPluginStorage` exposes `Get`, `Set`, `Remove` and `GetAll`. Keys are case-sensitive. `Set(key, null)` removes the key. Store small strings or serialized preferences. Writes persist to `plugins-data/<plugin-id>/storage.json`. Keep secrets out of this file and the logs.
- Use `IPluginContext.DataDirectory` for larger plugin-owned files. Use `PluginDirectory` to read packaged resources. An update can replace that directory.
- The settings factory receives no `ILayoutContext`. For background work, keep the plugin's `Dispatcher`, own a cancellation source for the page, and marshal control changes through `Post` or `InvokeAsync`. Ignore late completions after disposal.
- The host detaches the root before awaiting `DisposeAsync` with a three-second timeout. Release subscriptions and timers there. During unload the host requests closure through `ClosingSettings`. Keep page disposal independent of plugin disposal.

## Command hotkeys

### Declaring a default

Place `hotkey` directly on a command next to `returnType`, as in Quick Note. Omit the field to ship a command without a default. A user can still assign a shortcut in **Settings → Global hotkeys**. An empty string in the manifest fails validation.

[HotkeyGesture](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Settings/HotkeyGesture.cs) accepts Ctrl, Alt, Shift and Win, with Control and Windows as aliases. Modifiers normalize to that order. Letters, digits, navigation keys and supported punctuation require a modifier. F1 through F24 may stand alone.

| Value | Interpretation |
| --- | --- |
| `"shift+control+n"` | Normalized to `Ctrl+Shift+N` |
| `"Alt+PageDown"` | Modified navigation key |
| `"F8"` | Valid without a modifier |
| `"N"` or `"Ctrl+"` | Invalid. Supply a complete combination |
| Missing field | User assignment only |

A valid combination can still be occupied by Windows, the launcher or another application. Leave registration to the host. The plugin should remain usable from search if registration fails.

### Overrides, removal and conflicts

The host identifies a binding by `pluginId:commandId`. Quick Note uses `quick-note:copy`. Keep IDs stable across versions so the user's preferences continue to apply.

| User action | Entry in `CommandHotkeys` | Effective shortcut |
| --- | --- | --- |
| Assign or change | A gesture string | User's choice |
| Remove | Empty string | Unbound, even if the plugin declares a default |
| Restore default | Entry deleted | Manifest value, or unbound when omitted |

[HotkeyPageViewModel](https://github.com/yiszza/XTools/blob/master/src/XTools/ViewModels/Settings/HotkeyPageViewModel.cs) attempts the binding before persisting a change. During [synchronization](https://github.com/yiszza/XTools/blob/master/src/XTools/MainWindow.axaml.cs), explicit overrides take priority over defaults. Within each group the host sorts by command key using ordinal comparison. The first occurrence of a normalized gesture wins and subsequent duplicates are logged. A plugin update cannot override an explicit removal.

### What runs when the user presses a hotkey

| Command type | Input and behavior |
| --- | --- |
| `action` | Calls `ExecuteHotkeyAsync` with empty text and no items. The default implementation delegates to `ExecuteAsync`. The host does not open the launcher first. |
| `ui` | Shows the launcher without importing the clipboard, then calls `CreateLayout` with empty input. Provide a useful empty state. |
| `results` | Shows the launcher, seeds the search with the first keyword or the command name, and refreshes that command. The user still chooses a result. |

For an action, `PreserveLauncherOnHotkey` defaults to `false`. The normal hotkey path closes an open plugin layout before dispatch. Quick Note sets it to `true` so an ongoing task stays visible. This also skips the usual refresh after `CopyText` or `KeepOpen`. The host still applies the returned action. Returning `Hide` or `PasteText` will hide the launcher.

A command that normally needs pasted files should handle empty input explicitly. Check [MainViewModel.Activation](https://github.com/yiszza/XTools/blob/master/src/XTools/ViewModels/Main/MainViewModel.Activation.cs) for dispatch and [CommandActivationTests](https://github.com/yiszza/XTools/blob/master/tests/XTools.Ui.Tests/CommandActivationTests.cs) for coverage.

## Manifest reference

The root file is `plugin.json`. [ManifestLoader](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Manifest/ManifestLoader.cs) limits it to 256 KiB. [ManifestValidator](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Manifest/ManifestValidator.cs) validates the normalized model before the host loads code.

| Field | Rules |
| --- | --- |
| `schemaVersion` | Required integer, currently `1` |
| `id` | Required, 2–63 characters. Use lowercase ASCII letters, digits and hyphens, starting with a letter or digit |
| `name`, `description` | Name required, up to 50 characters. Optional description up to 200 characters. The same limits apply to commands |
| `version` | Required semantic version of your plugin |
| `contractVersion` | Declare the [contract version](https://github.com/yiszza/XTools/blob/master/src/XTools.Contracts/Inputs.cs) used to build the plugin. The host checks the major version. Omitting it produces a warning |
| `minHostVersion` | Optional semantic version. Set it when you rely on a particular host feature. A lower host version fails validation |
| `entryAssembly`, `entryType` | Required relative DLL path and fully qualified name of a concrete `IPlugin` with a public parameterless constructor |
| `icon`, `author`, `homepage`, `tags` | Optional metadata. Use a relative icon path, preferably SVG. Icons over 1 MiB are ignored. Up to five tags are retained |
| `locales` | Localized names and descriptions, plugin tags and command keywords. Keep base fields in English and put other languages in [locale overrides](#localize-the-manifest) |
| `commands` | Nonempty array. Each command needs a unique `id` (1–63 characters, same alphabet as plugin IDs), `name`, `returnType` and `match` |

Command entries may also specify `description`, `icon`, `hotkey` and `locales`. Keep icons and entry assemblies inside the plugin directory. Absolute paths and parent traversal segments are rejected.

## Matching and command handlers

### Input filters

Every command declares at least one `match.inputTypes` value. A text query without attachments requires `text`. For pasted content, [SearchService](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Search/SearchService.cs) checks **every** item. All images require `image`, all files require `file`, and directory items are rejected. A pasted PNG image and a file named `photo.png` are distinct inputs.

```json
{
  "inputTypes": ["image", "file"],
  "keywords": ["inspect", "dimensions"],
  "fileExtensions": ["png", "jpg", "jpeg"]
}
```

This match object accepts pasted images and the listed file types. A batch containing a PDF fails the file filter. Specify lowercase extensions without leading dots. `LauncherInput.Text` and `Items` can coexist. Use `ImageItem.OpenRead()` to support both in-memory PNG data and file-backed images. Dispose the returned stream. Use `FileItem.Path` for files.

For text search, supply up to five [base keywords and five per locale](#search-by-localized-keywords), plus an optional `regex` of at most 500 characters. The regex contributes to discovery. Always validate input again before executing. Implement `IInputMatcher.CanMatch` for fast content checks and `IsFallback` for a lower-priority match. Keep network requests and side effects out of matching.

### Actions

Map each command ID to the correct interface in `GetHandlers()`. An [IActionCommandHandler](https://github.com/yiszza/XTools/blob/master/src/XTools.Contracts/Plugin.cs) returns a [CommandAction](https://github.com/yiszza/XTools/blob/master/src/XTools.Contracts/Results.cs). The [window service](https://github.com/yiszza/XTools/blob/master/src/XTools/Platform/WindowService.cs) applies it.

| Action | Host behavior |
| --- | --- |
| `KeepOpen(message)` | Leaves the launcher in its current state and requests a toast for nonempty text |
| `Hide()` | Hides the launcher and resets the search |
| `CopyText(text)` | Writes the clipboard and requests a success or failure toast |
| `PasteText(text)` | Writes the clipboard, hides the launcher and sends the paste shortcut |
| `OpenUrl(url)` | Validates an absolute HTTP or HTTPS URL and opens it through the shell |
| `OpenPath(path)`, `ShowInFolder(path)` | Opens a local target or asks Explorer to locate it |

### Result lists

Implement `IResultsCommandHandler.QueryAsync` to produce `CommandResultItem` values. Each item needs a stable `Id` and a `Title`. Optional fields include `Subtitle`, `Icon` and `Score`. Treat searches as repeatable and cancellable. Put side effects in `ActivateAsync`, which receives the selected `itemId`. Recheck availability there if the underlying data can change.

For example, this handler offers two formats for the same text. Register it under a command whose `returnType` is `results`.

```csharp
using XTools.Contracts;

public sealed class CaseHandler : IResultsCommandHandler
{
    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(
        CommandContext context, LauncherInput input)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<CommandResultItem>>(
        [
            new() { Id = "upper", Title = input.Text.ToUpperInvariant() },
            new() { Id = "lower", Title = input.Text.ToLowerInvariant() }
        ]);
    }

    public Task<CommandAction> ActivateAsync(
        CommandContext context, LauncherInput input, string itemId) =>
        Task.FromResult<CommandAction>(itemId switch
        {
            "upper" => new CommandAction.CopyText(input.Text.ToUpperInvariant()),
            "lower" => new CommandAction.CopyText(input.Text.ToLowerInvariant()),
            _ => new CommandAction.KeepOpen("Select a result again.")
        });
}
```

### Launcher layouts

Implement `IUiCommandHandler.CreateLayout` and return a fresh `ILayout` with an unattached Avalonia control as its `Root`. Set `SearchBoxPlaceholder` and implement `OnSearchTextChanged` to filter content as the user types. Call `context.Close(action)` to finish.

#### How the launcher sizes a panel

XTools measures the root at mount time to choose the window width, then measures its height at that width. The width stays stable as results arrive. When content grows or shrinks, the launcher adjusts its height. A change to the display configuration or scaling triggers a fresh measurement of both dimensions.

The host applies these limits in device-independent pixels (DIP).

| Dimension | Minimum | Maximum |
| --- | ---: | --- |
| Window width | 760 | 1,100 or the work area width minus 80, whichever is smaller |
| Height below the search bar, including the frame and row gap | 120 | Work area height minus 120 |

The minimum takes precedence if the work area is unusually small. The search bar adds 64 DIP to the window height. These limits apply to launcher commands. [Settings pages](#settings-pages) use the settings container.

#### Showing asynchronous results

Use `context.Dispatcher.Post` to update controls when background work completes. Check `context.CancellationToken` inside the callback before applying the result. Updating text or visibility triggers normal Avalonia layout. Let the root size to its content and give long details a scrollable region so the heading stays visible at the height limit.

```xml
<Grid RowDefinitions="Auto,*" RowSpacing="8">
  <TextBlock x:Name="Heading" TextWrapping="Wrap" />
  <ScrollViewer Grid.Row="1" HorizontalScrollBarVisibility="Disabled"
                VerticalScrollBarVisibility="Auto">
    <TextBlock x:Name="Details" TextWrapping="Wrap" />
  </ScrollViewer>
</Grid>
```

Test with a short loading message, a long result and a second short result. The window should grow, allow scrolling at the limit and shrink again when the details disappear.

See [IndexStatusLayout.axaml](Index/Views/IndexStatusLayout.axaml) for a fixed heading and scrollable details. [IndexStatusLayout.cs](Index/Views/IndexStatusLayout.cs) updates the panel after the service responds.

## Lifecycle and distribution

1. **Load.** The host creates the entry type, awaits `InitializeAsync` and retrieves the handler map. Keep the whole load path within the current five-second budget. Log diagnostics through `IPluginContext.Log`.
2. **Invoke.** [PluginInvocationService](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Plugins/PluginInvocationService.cs) dispatches asynchronous handlers on worker threads. At most eight queries per plugin run concurrently. Additional queries are skipped while all slots are occupied. Queries have a two-second timeout and result activation has ten seconds. Direct actions have no fixed invocation timeout. Honor `CommandContext.CancellationToken` and set timeouts on external I/O. Three consecutive reported failures can disable a loaded plugin.
3. **Unload.** Stop background work, detach static handlers and dispose resources. Plugin disposal has a three-second budget. A collectible [load context](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Plugins/PluginLoadContext.cs) can remain alive if something outside the plugin retains its types or instances. Plugins execute inside the host process.
4. **Package.** Include the manifest, entry DLL, dependency metadata, private assemblies, icons and other resources. Preserve native dependency paths such as `runtimes/win-x64/native/`. Avoid copying host-owned assemblies from a shared build output.
5. **Distribute.** For local testing select the folder containing `plugin.json`. For a store, place each package under `plugins/<folder>/` in a local directory or Git repository. [StoreService](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Store/StoreService.cs) scans that level. Keep each README within 512 KiB. Include a package `README.md` and optional localized variants such as `README.zh.md`. [PluginReadme](https://github.com/yiszza/XTools/blob/master/src/XTools.Core/Plugins/PluginReadme.cs) prefers the current language.
6. **Update.** Keep the plugin ID stable and increase `version` for a store update. Local installation supports reinstalling the same version. Test with a saved setting, a customized hotkey and an open layout. Check that the new code loads and the user's preferences survive.

## Troubleshooting

| Symptom | First checks |
| --- | --- |
| NuGet cannot find `XTools.Contracts` | Run `dotnet nuget list source`. Check that an enabled source contains the requested version and that any package source mapping allows `XTools.Contracts` |
| Installation rejects the folder | Check the package root, entry filename, manifest diagnostics, version requirements and hotkey syntax |
| A command fails to register or appear | Compare the manifest ID with the handler key, check its interface and try input that meets all filters |
| No Settings button | Confirm the plugin is loaded and the entry class implements `GetSettingsPage` |
| Settings opens as unavailable | Look for a null layout, a reused or parented root, a window, or a factory exception |
| The shortcut does nothing | Check the effective binding, explicit removal, duplicate gestures and Windows registration. Test the command from search separately |
| Search works but the shortcut fails | Test empty input for actions and UI. For results, try the first keyword as a query |
| Edits appear to be lost | Verify that Save ran, the same plugin ID and data root are in use, and storage writes succeeded |

Inspect the active profile's `logs/` directory for load and invocation failures. For an isolated profile see the [desktop test procedure](https://github.com/yiszza/XTools/blob/master/AGENT.md#isolated-desktop-tests).
