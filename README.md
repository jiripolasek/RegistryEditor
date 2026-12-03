<div align="center">

<img src="./art/logo.svg" alt="Modern Registry Editor logo" width="200" height="200">
<h1 align="center">Modern Registry Editor</h1>

</div>

Browse, edit, and investigate the Windows registry in a native app with tabs, familiar Explorer-style navigation, and tools for understanding changes.

<div align="center">

[Project website](https://registryeditor.jiripolasek.com/)

</div>


<div align="center">
<img src="./art/screenshot_03.png" alt="Modern Registry Editor with synthetic Contoso Orion settings and the BatchSize DWORD preview, framed by the hero headline and landscape." />
</div>

## Features

- *Tabbed navigation* keeps independent back and forward history for each tab. Reorder, duplicate, or reopen tabs, restore saved sessions, and drag registry tabs into new or existing windows. Filter breadcrumb menus by name or jump between matching local HKCU and HKLM paths.
- *The omnibox* accepts standard registry paths, PowerShell paths, and `.reg` headers. Find favorites, recent locations, and open tabs from the address bar. Type `?` to search the registry or `>` to run a command.
- *Registry browsing* pairs a lazy-loading tree with a sortable, filterable list of keys and values. Resize, reorder, and choose columns for details such as key last-write times and link targets. Switch to a values-only list, follow supported registry links, or select multiple rows with checkboxes or a drag rectangle.
- *Registry editing* supports creating, copying, deleting, and renaming keys and values, including inline rename. Duplicate a value while preserving its type and exact bytes. Use typed editors for strings, multi-strings, DWORDs, and QWORDs, or edit the bytes of any registry value in synchronized hex and ASCII panes.
- *Undo and redo* track registry edits per tab. Use Ctrl+Z or Ctrl+Y to undo or reapply an edit. Conflict checks protect later changes, and blocked actions link to the journal.
- *Registry search* offers Find Next and progressive result tabs. Search names, data, and saved notes. Filter by value type, key last-write date, or values you edited or explicitly inspected. Inspection history is opt-in. Save a search for later or cancel a scan and keep its matches.
- *Registry Usage* ranks subkeys by the size of their stored value data. Drill down to see which branches account for the most bytes and how many keys and values they contain.
- *Find anomalies* scans for malformed values, unusual key and value names, broken registry links, and VirtualStore copies. The scan is read-only.
- *Web search* looks up a key path or value name in your default browser using Bing, Google, DuckDuckGo, or a custom search URL. Searches exclude value data and remote computer names.
- *The value inspector* follows your selection beside or below the registry list. Read full text, interpret bytes as numbers, text, GUIDs, or timestamps, and reveal supported local file paths in File Explorer.
- *Snapshots and the change journal* let you compare branch snapshots, export selected differences, and review persistent before-and-after records of app edits. Revert recorded edits with conflict checks or archive them.
- *Live watches* show timestamped before-and-after data for local keys and individual values. Pause the view while capture continues, follow the latest changes, or stop and restart a watch.
- *Script export* copies selected snapshot differences, journal entries, or watch observations as PowerShell or `reg.exe` scripts for review and reuse.
- *The experimental PowerShell terminal* opens at a local registry key. After enabling it, you can share a registry path in either direction between the browser and PowerShell 7, or let the browser follow the shell as you navigate.
- *Favorites, notes, and workspaces* keep frequently used locations and context together. Organize bookmarks into folders and open them from an optional Favorites bar or dropdown. Attach notes to keys or individual values, and share a note across a branch for values with the same name. Save tabs, searches, and watch definitions as a workspace and reopen it in its own window.
- *Registry files and reports* include a `.reg` editor that shows highlighted source alongside the key and value instructions. Jump to errors by line, save edits, and choose the 32-bit or 64-bit view before importing. Export a branch or the entire registry. Save, load, or unload native hives, and print individual keys, branches, or the entire registry.
- *Windows integration* includes 32-bit and 64-bit registry views, native permissions dialogs, and opening a location as administrator. Use `regedit2://` links and taskbar Jump List shortcuts for windows and favorites. Remote registry connections are available as a preview.
- *Appearance settings* include system, light, and dark themes with Mica or Acrylic backdrops. Customize toolbar buttons, data fonts, list spacing, and the status bar. Open tools in tabs, the right sidebar, or the resizable bottom panel.

For workflows and keyboard shortcuts, see the [user guide](docs/user/Guide.md). Changes since 0.1.0 are in the [0.2.0 release notes](CHANGELOG.md#020---2026-12-02).

## Installation

Download the latest [release](https://github.com/jiripolasek/RegistryEditor/releases/latest). Installers and portable ZIPs are available for x64 and ARM64.

For the portable version, extract the ZIP and run `regedit2.exe`. Current installers are unsigned.

See [Development](docs/dev/readme.md) to build and run from source.

## Usage

Open a registry location with the address bar, or pass a path to the executable:

```powershell
.\regedit2.exe 'HKCU\Software\Microsoft'
.\regedit2.exe 'HKLM\SOFTWARE' --32
```

After the first launch, `regedit2://` links can open local registry locations. See [paths and links](docs/user/Guide.md#open-a-registry-path-or-link) for syntax and remote connections.

Registry edits apply immediately. See [data and permissions](docs/user/Guide.md#data-and-permissions) for backup, import, and recovery behavior.

## Development

[Development guide](docs/dev/readme.md)

## Licence

[Apache License 2.0](LICENSE.txt)

## Author

[Jiří Polášek](https://jiripolasek.com)
