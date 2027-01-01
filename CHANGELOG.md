# Changelog

## 0.4.0

The new translations are machine-assisted. Feedback on registry terminology, unclear commands, and text that gets cut off is welcome; see [review a translation](docs/user/Guide.md#review-a-translation).

### Added

- *App language* adds Czech, Dutch, French, German, Italian, Japanese, Korean, Polish, Portuguese (Brazil and Portugal), Spanish, and Chinese (Simplified and Traditional). Choose a language in Settings > General > Appearance; the app offers to restart now or later. By default, Registry Editor follows the Windows display language and falls back to English.
- *Settings search* groups results by heading and lets you change common preferences directly in the results. It also checks for typos and abbreviations when there’s no direct match. Filter by Modified settings to find changes and reset one preference at a time.
- *Search results* can move to another window while staying linked to their registry tab. Open matches while keeping the results visible, or return the results to the browser panel. Moving results preserves the filter, selection, and scroll position, and a running search continues.
- *Startup and new tabs* can open at Computer. Startup can also restore previous tabs or open a saved workspace. Saved searches and watches stay idle, and the app asks before connecting to remote computers.
- *File Explorer integration* adds Preview in Modern Registry Editor to the `.reg` file context menu and offers the app in Windows Default apps. When selected as the default handler, `.reg` files show a dedicated registry document icon. Setup leaves the existing default unchanged. After installation, use `regedit2` from the Run dialog without replacing Windows Registry Editor.
- *Command-line launches* can open multiple tabs in a new or existing window, select or inspect values, open a copied location or saved workspace, preview `.reg` files, and start searches, watches, usage scans, or anomaly scans. Value-specific `regedit2://` links preserve the registry view.
- *Terminal search* uses `regedit2 find` to search without opening a window and output text, JSON, or links. The `regedit2.com` launcher waits for help, version, and search output.

### Changed

- *Settings* are organized into sections. Preferences stay in sync across windows, while each window keeps its own tabs and layout. Adjust List spacing from either General or Registry browser.
- *Tab dragging* shows where a tab will land and scrolls the tab strip near either edge. Move Settings between windows without losing your search, filter, or scroll position.
- *Navigation pane* can be hidden entirely with Alt+L or by dragging the divider to the left edge. Each tab remembers its previous width. Restore the tree from the status bar or beside Back when the status bar is hidden.
- *Registry tree* hides the arrow beside keys known to have no subkeys. You can turn off automatic checks for remote keys under Settings > Registry browser > Navigation.
- *Fluent icons* use theme-aware accents. Choose the Windows accent, Fluent blue, or monochrome under Settings > General > Appearance, with a live preview and updates across open windows.
- *German translation* uses clearer registry terminology and shorter labels based on review feedback.

### Fixed

- *Pinned sidebar* no longer slides the registry tree and list sideways when you open or close it.
- *Agent registry access* shows the current policy in every Settings window and restores the previous selection if saving fails.
- *Markdown dependency* was updated to address a security vulnerability in YamlDotNet.

## 0.3.0 - 2026-12-12

### Added

- *Agent chat (preview)* can explain a key, compare registry views, or run the anomaly scanner. Press Ctrl+Shift+J or type `@agent` followed by a question in the address bar. Connect GitHub Copilot, Codex, Claude Code, or a custom Agent Client Protocol (ACP) agent in Settings.
- *Chat context* follows the current key. Pin it, drag in another key, attach a text file, or opt in to sharing registry notes. By default, the agent must ask before reading outside the current scope.
- *Change proposals* let you review edits to existing values and a key rename together. Check the original and proposed values, confirm the destination path, and choose whether to apply the changes. You can save value-only proposals as `.reg` files.
- *Saved chats* keep drafts and proposals across windows and restarts. Return to the source tab, rename a chat, or copy or save the conversation as Markdown.
- *All changes* groups entries by key in the registry file preview. Press Alt+4 to see changes across the file. Switch back to the preview tree to inspect one key at a time.

### Fixed

- *Change Journal* keeps Undo on the key it checked, even if another key takes its place at the same path.
- *Key rename proposals* detect changes to the source key’s values or immediate subkey names even when the last-write timestamp stays the same.
- *Taskbar grouping* keeps modal dialogs with the main window. Registry file previews stay independently accessible and group with Registry Editor.
- *Debug builds* compile with XAML binding diagnostics enabled for the registry tree and list.

## 0.2.0 - 2026-12-02

### Added

- *Registry file preview* shows a `.reg` file’s instructions alongside its highlighted source. Open or drop a file, edit it, and jump from a problem to its line. Save the file or import it into the selected 32-bit or 64-bit view. The preview also shows follow-up reminders supplied by the file.
- *Tab tear-out* lets you drag registry tabs into new or existing windows. The Move tab to menu works with registry tabs and supported tool pages. Open a saved workspace in its own window and access the same Favorites across windows.
- *Omnibox shortcuts* let you switch tabs, find favorites and recent locations, search the registry, or run commands. Type `?` for search or `>` for commands. Breadcrumb menus can also filter hives, ancestors, and child keys by name.
- *Advanced search* can filter by key last-write date, values you edited, or values you explicitly inspected. Inspection history is opt-in. Combine key names, value names, data, and notes in a query, copy the query from results, or save it for reuse.
- *Find anomalies* scans a branch or all hives for malformed value data, unusual key and value names, broken registry links, and VirtualStore copies. Start a read-only scan from the registry browser or omnibox.
- *Registry Usage* ranks subkeys by stored value bytes and shows recursive key and value counts. Drill down to a subkey and use Back, Forward, or Up to explore the results.
- *Value notes* can apply to an individual value or to values with the same name across a branch. Shared notes can also match type and byte length. The inspector shows matching notes, and the Notes organizer searches names, paths, and note text.
- *Binary editing* uses synchronized hex and ASCII panes with byte-level Undo and Redo, insert and overwrite paste, and Go to offset. The raw-byte viewer and byte interpreter use the same control.
- *PowerShell integration* is experimental and off by default. Regedit asks for confirmation the first time you enable the terminal. With PowerShell 7, open a shell at a local registry key, send the current key in either direction, or let the browser follow the shell. Review generated scripts before running them. Windows PowerShell 5.1 is available as an optional fallback.
- *Favorites shortcuts* let you open bookmarks and browse folders from an optional bar or toolbar dropdown. Switch open folder menus on hover, organize favorites by drag and drop, and pin or unpin toolbar shortcuts directly from Tools.
- *Rectangle selection* lets you select registry rows by dragging across them. You can also use row checkboxes or Select All. Drag selected entry names to copy their paths as text. The status bar shows how many rows match a filter, and the status bar, inline preview, and detail pane show selection counts.
- *Close confirmation* is optional. When enabled, it asks before closing a window with multiple tabs, including tabs in the bottom panel.

### Changed

- *In-app notifications* show operation progress, cancellation, and follow-up actions over the workspace. Reopen earlier messages from Recent notifications.
- *Registry exports* and snapshot patches use quoted strings, `dword:` values, and wrapped hex lines like Windows Registry Editor. Values that cannot be represented losslessly as text retain their exact bytes in hex.
- *Forward button visibility* now defaults to When available, which shows the button when the tab has forward history. Choose Always or Never in Settings. Existing visibility preferences are preserved.
- *Omnibox suggestions* rank exact and prefix matches first and show favorites, recent locations, and hives when the field is empty. The separate search box is optional, and Ctrl+F opens omnibox search when it is hidden.
- *Search results* keep up to 16 MiB of full value data per search alongside compact previews. Choose Inspect current value to read the latest value from the registry.
- *Large registry lists* do less work while scrolling, selecting rows, and navigating. Moving on cancels pending reads, and closing browser tabs releases their list and tree data.
- *Registry dialogs* have clearer layouts.
- *The app icon* is easier to distinguish at caption and taskbar sizes.
- *Runtime updates* bring the self-contained app to .NET 11 and Windows App SDK 2.6.5.

### Fixed

- *Snapshot comparison* returns control to the window after it finishes.
- *Toolbar menus* show submenu arrows in overflow again, and the Tools menu opens without crashing in Native AOT builds.
- *Keyboard focus* stays in the registry list after address-bar navigation and Undo or Redo. Returning through history restores the selected row.
- *Favorites folder selection* now follows the folder you click in the organizer and sidebar.
- *Status bar buttons* respond to clicks again.
- *Registry list scrolling* keeps the vertical scrollbar at the edge of wide lists. Fast scrolling in light and dark themes no longer flashes the list background.
- *The tab strip* keeps overflowing tabs clear of the window caption buttons.

## 0.1.0 - 2026-11-16

Initial release of Modern Registry Editor.

### Added

- Native Windows registry editor with 32-bit and 64-bit registry views, a lazy-loading tree, breadcrumbs, address suggestions, and independent navigation history for each tab.
- Tab reordering and duplication, tab context menus, reopening closed registry tabs, middle-click navigation, and session restoration.
- Flexible registry path input and Copy path as… for PowerShell drive paths, provider paths, and `.reg` headers. Switch between matching local HKCU and HKLM paths or follow supported registry links.
- Sortable, filterable lists with resizable, reorderable, and selectable columns, including key last-modified times, child counts, notes, and link targets. Remembered layouts, optional parent rows, and automatic or manual tree synchronization.
- Create, copy, delete, and rename keys and values, including inline rename and value duplication that preserves the type and exact bytes.
- String, multi-string, DWORD, QWORD, and raw-byte editors, including uncommon registry types. Hex and ASCII views, decimal and hexadecimal numeric readouts, optional input conversions, and explicit multiline string editing.
- Per-tab Undo and Redo with Ctrl+Z and Ctrl+Y, conflict checks, and links to blocked edits in the journal. Text fields retain their own editing shortcuts.
- Progressive registry searches with value-type filters, cancellation that retains matches, named saved searches, result filtering, and F3 navigation through the active result set.
- Resizable value inspector beside or below the registry list, with full text, hex and ASCII data, numeric interpretations, GUIDs, and timestamps. Reveal supported local file paths in File Explorer.
- Branch snapshots, comparison of saved snapshots with the live registry, and export of selected differences as `.reg` patches.
- Persistent change journal with before-and-after data, conflict-checked revert, archive filters, and raw-byte comparison.
- Live watches for local keys and individual values, with timestamped before-and-after data, pause viewing, follow latest, stop, and restart controls.
- Copy selected snapshot differences, journal entries, or watch observations as PowerShell or `reg.exe` scripts.
- Favorites organized into folders, searchable key notes with automatic saving and retry, and named workspaces containing registry tabs, searches, and watch definitions.
- Favorites and Notes in a resizable right sidebar, plus a shared bottom panel for Search, Journal, and Watches. Move tools between panels and main tabs without losing their context.
- Import and export `.reg` files, export the entire registry, save/load/unload native hives, and print a key, branch, or the entire registry.
- Native Windows permissions dialogs, administrator launch, `regedit2://` links, and taskbar Jump List shortcuts for new windows and favorites.
- Preview support for remote registry connections, including alternate Windows credentials kept in memory while the connection is in use.
- Configurable web search for key paths and value names using Bing, Google, DuckDuckGo, or a custom URL. Queries exclude value data and remote computer names and anonymize user SIDs under HKEY_USERS.
- System, light, and dark appearance with Mica or Acrylic backdrops, customizable toolbar buttons, data fonts, list spacing, address display, and status bar visibility.
- Keyboard navigation, an in-app shortcut reference, Help and About, Fluent icons, and teal cube-pyramid app artwork.
- Local diagnostic logs, recovery backups for unreadable settings, and separate user and developer documentation.

### Packaging

- Self-contained Native AOT release build profiles for x64 and ARM64, with portable ZIP archives and separate debug symbols.
- Inno Setup installer tooling for per-user or per-machine installation, protocol registration, upgrades, and uninstall that retains user settings, with production signing support.
