<div align="center">

<img src="./art/logo.svg" alt="" width="96" height="96">
<h1>Modern Registry Editor</h1>

Browse the Windows registry in tabs, undo edits, and watch keys change in real time.

[Download for Windows](https://github.com/jiripolasek/RegistryEditor/releases/latest) · [User guide](docs/user/Guide.md) · [Project website](https://registryeditor.jiripolasek.com/)

</div>

![Modern Registry Editor showing the selected BatchSize DWORD and its value in the preview pane](./art/screenshot_03.png)

> This README describes the upcoming 0.4.0 release and the current source. The latest stable download is 0.3.0 and does not include all the features described below.

## Features

### Browse and edit

- [*Choose an app language*](docs/user/Guide.md#choose-an-app-language) or follow the Windows display language. The upcoming 0.4.0 release adds 13 translations.
- *Search Settings* and change preferences directly in the results. Filter by **Modified settings** to find and reset individual changes.
- *Browse in tabs* and drag them between windows. Save tabs, searches, and watches as a workspace, and choose what opens at startup or in a new tab.
- *Search* names, value data, and notes. Filter by value type or the date a key last changed, and move results to another window while browsing matches.
- *Edit values* as text, numbers, or raw bytes. Preview `.reg` files from the app or File Explorer before importing them.
- *Customize icons* with the Windows accent, Fluent blue, or a monochrome appearance.

### Investigate

- [*Agent chat (preview)*](docs/user/Guide.md#agent-chat-preview) lets you ask about the current key with GitHub Copilot, Codex, Claude Code, or a custom ACP agent. Review proposed edits before applying them.
- *Find anomalies* scans a branch for broken registry links and malformed values.
- *Registry Usage* ranks subkeys by how much value data they store.
- *Track changes* with live watches on local keys. Compare a branch with a saved snapshot or revert an edit from the journal.

### Manage and automate

- *Manage key permissions* in the Windows security dialog, including ownership and auditing. Reopen a local key as administrator when needed.
- *Remote registry (preview).* Browse `HKLM` or `HKU` on another computer in the 32-bit or 64-bit view.
- *Back up a branch* as a hive file that preserves permissions. Load it under a temporary key for inspection, then unload it.
- *Script changes* by copying selected snapshot differences as PowerShell or `reg.exe` commands. Open the experimental PowerShell 7 terminal at a local key, or search from a terminal with `regedit2 find`.

[User guide](docs/user/Guide.md) · [What’s coming in 0.4.0](CHANGELOG.md#040-upcoming) · [Review a translation](docs/user/Guide.md#review-a-translation) · [Keyboard shortcuts](docs/user/Guide.md#keyboard)

## Installation

Download the latest stable [release](https://github.com/jiripolasek/RegistryEditor/releases/latest), or see the [releases page](https://github.com/jiripolasek/RegistryEditor/releases) for previews. Installers and portable ZIPs are available for x64 and ARM64.

For the portable version, extract the ZIP and run `regedit2.exe`. Current installers are unsigned.

See [Development](docs/dev/readme.md) to build and run from source.

## Usage

In a terminal, run `regedit2 --help` for the [command-line reference](docs/user/Guide.md#show-command-line-help-and-version) and examples or `regedit2 --version` to check the build. The console launcher waits for the output and returns immediately when opening the editor. From **Run** (Win+R), use `regedit2.exe --help` for a window with copyable examples.

Open a registry location with the address bar or pass a path to the executable. Use `--tab` between paths to open them in one window. Each tab defaults to the 64-bit view.

```powershell
.\regedit2.exe 'HKCU\Software\Microsoft'
.\regedit2.exe 'HKCU\Environment' --value TEMP
.\regedit2.exe 'HKCU\Environment' --inspect TEMP
.\regedit2.exe 'HKLM\SOFTWARE' --32
.\regedit2.exe 'HKLM\SOFTWARE' --32 --tab 'HKLM\SOFTWARE' --64
```

Use `--new-tab` to append the requested tabs to an existing editor window. If none is available, a new window opens. Use `--new-window` to open a separate window explicitly. See [choosing a window](docs/user/Guide.md#choose-a-window-from-the-command-line).

Use [`--clipboard`](docs/user/Guide.md#open-a-location-from-the-clipboard) in place of a registry path or link. For example, `regedit2 --new-tab --clipboard` opens a copied location in a new tab.

Use `--value` with a name to select a value or `--default` to select the unnamed value. Use `--inspect` with a name or `--inspect --default` to open the Value inspector dialog.

Use [`--find-dialog`](docs/user/Guide.md#open-the-find-dialog) to choose search criteria before running a search. Start an [investigation](docs/user/Guide.md#start-an-investigation-from-the-command-line) immediately with `--search 'proxy match:names'`, `--watch`, `--usage`, or `--anomalies`.

Use [`find`](docs/user/Guide.md#search-from-the-terminal) to print results in the terminal without opening a window. For example, `regedit2 find HKCU\Environment "TEMP match:names" --format json` returns a JSON array. Use `--format links` to print links you can open in the editor.

Use `regedit2.exe --preview changes.reg` to review a registry file without importing it. Add `--32` to start the preview in the 32-bit view.

Open a [saved workspace](docs/user/Guide.md#open-a-workspace-from-the-command-line) with `regedit2.exe --workspace "Windows Explorer"`. This keeps your usual startup setting and leaves saved searches and watches idle.

The first launch registers `regedit2://` links for your Windows account. Right-click a local key or value and choose **Copy as link** to preserve its registry view. For example, `regedit2://HKCU/Environment?view=64&value=TEMP` selects `TEMP` in the 64-bit view. Leave `value=` empty for the unnamed value. See [paths and links](docs/user/Guide.md#open-a-registry-path-or-link) for syntax and remote connections.

Direct registry edits apply immediately. Agent proposals require your review and confirmation. See [data and permissions](docs/user/Guide.md#data-and-permissions) for backup, import, and recovery behavior.

## Development

[Development guide](docs/dev/readme.md)

## Licence

[Apache License 2.0](LICENSE.txt)

## Author

[Jiří Polášek](https://jiripolasek.com)
