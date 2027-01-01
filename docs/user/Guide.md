# User guide

To explore a key, press Ctrl+L, enter `HKCU\Software\Microsoft`, and press Enter. Select a value and press Ctrl+I to inspect its data. Edits take effect immediately. [Backups, imports, and permissions](#data-and-permissions)

- [Open a path or link](#open-a-registry-path-or-link) · [Browse and edit](#browse-and-edit) · [Search the registry](#search-the-registry)
- [Windows integration](#windows-integration) · [Choose an app language](#choose-an-app-language) · [Review a translation](#review-a-translation) · [Search Settings](#search-settings)
- [Investigate a branch](#investigation-tools) · [Agent chat](#agent-chat-preview) · [Compare snapshots](#snapshots-and-comparison) · [Organize your work](#organize-your-work)
- [Manage files and access](#data-and-permissions) · [Use PowerShell at a key](#use-powershell-at-a-key) · [Keyboard shortcuts](#keyboard)

## Windows integration

Open **Settings > General > Windows integration** to choose how Windows opens registry files or to find the installer and this guide.

**Open .reg files in Modern Registry Editor.** Select **Open Default apps** and choose **Modern Registry Editor** for `.reg`. If Windows opens the full list of default apps, search for `.reg`. Double-clicking a file now opens a [preview](#preview-and-import-a-registry-file). You still have to confirm an import. Each account chooses its own default, even on a shared installation.

**Switch to an all-users installation.** The same installer supports both modes. To switch from a per-user installation without keeping two copies, follow these steps.

1. Select **Get installer** and download the [x64 or ARM64 Setup executable](https://github.com/jiripolasek/RegistryEditor/releases/latest) for your PC.
2. Close all editor windows and uninstall the current per-user copy from Windows Settings. Your preferences are retained. Skip this step if you run a portable copy.
3. Run Setup, choose **Install for all users**, and approve the administrator prompt. For a command-line installation, use `/ALLUSERS`.
4. Open Modern Registry Editor from Start. Under **Windows integration**, check for **Installed for all users**. Review the default for `.reg` if you previously changed it.

### Compatibility with Windows Registry Editor

Changing the default app for `.reg` files affects double-clicks for your account. Neither installation mode redirects `regedit.exe`.

When you open **Settings > General**, Modern Registry Editor checks whether Windows redirects `regedit.exe` for all users. It leaves the setting unchanged.

- If the target matches this copy of Modern Registry Editor or a registered installation, a compatibility warning appears at the top of General.
- If the target points to another app or debugger, an informational notice appears under **Windows integration**.
- If the target is unclear, a general warning appears at the top of General.

Select **Dismiss** to move a warning to the bottom of **Windows integration**. Your account remembers each dismissal across restarts. A new or changed override is evaluated separately. If you switch back to a previously dismissed override, its warning stays at the bottom. Removing the override clears the notice the next time you open Settings.

Modern Registry Editor does not support silent imports with `regedit /s`. A system-wide redirect to `regedit2.exe` can break unattended imports for other accounts. If you already use an external redirect, restore the original launch behavior with the tool that configured it before moving or uninstalling Modern Registry Editor. Otherwise, Windows may keep trying to launch a file that no longer exists.

## Open a registry path or link

After installation, press Win+R and type `regedit2` to open Modern Registry Editor. By default, `regedit` opens the Windows editor. If the Run dialog starts programs as administrator, it may only find an all-users installation. You can always launch the editor from the Start menu.

Paste a path into the address bar, or pass one or more paths to `regedit2.exe` from its directory. Explicit paths open in a new window regardless of your startup setting.

Under **Settings > General > Windows & tabs**, use **On startup** to choose what opens when you launch without a path.

- **Restore previous tabs** (default) reopens your saved registry tabs in one window.
- **Start at Computer** opens a single tab showing the local registry hives.
- **Open a saved workspace** lets you choose a [workspace](#save-and-reopen-a-workspace). Its tabs open at startup. Saved searches and watches stay idle. Registry Editor asks before connecting to remote computers. If the workspace is unavailable or you decline the connection, the window opens at **Computer**.

For **New tabs**, choose **Open at the current location** (default) or **Start at Computer**. This setting applies to Ctrl+T and the **+** button independently of **On startup**.

```powershell
.\regedit2.exe 'HKCU\Software\Microsoft'
.\regedit2.exe 'Computer\HKEY_LOCAL_MACHINE\SOFTWARE' --32
.\regedit2.exe '\\SERVER\HKLM\Software'
```

Put `--32` or `--64` before or after a path to select the registry view. The default is 64-bit. Quote paths containing spaces on the command line. The address bar, launch arguments, and favorites accept these forms.

| Form | Example |
| --- | --- |
| Hive alias or full name | `HKLM\Software`, `Computer\HKEY_LOCAL_MACHINE\SOFTWARE` |
| PowerShell drive or provider path | `HKLM:\Software`, `Registry::HKEY_LOCAL_MACHINE\Software` |
| Key heading in a .reg file | `[HKEY_LOCAL_MACHINE\Software]` |
| Remote path (preview) | `\\SERVER\HKLM\Software` |

The fully qualified `Microsoft.PowerShell.Core\Registry::` prefix also works. Pasted paths can have matching single or double quotes. Spaces at the end of a key name, including a name made entirely of spaces, are significant. Padding outside quotes or a `.reg` header is ignored.

### Show command-line help and version

From the installation directory, run either command on its own. Neither opens registry tabs or changes your saved session.

```powershell
.\regedit2 --help
.\regedit2 --version
```

In Command Prompt or PowerShell, both commands write to standard output. `--help` (also `-h` or `/?`) lists options and examples. `--version` (also `-v`) prints the version number from **Settings > Help and about**, including any prerelease label, followed by a newline.

With the default Windows command search order, `regedit2` selects `regedit2.com`. This launcher waits for help or version output before returning the prompt. For other commands it starts the editor and returns immediately. Keep `regedit2.com` beside `regedit2.exe` in a portable installation.

If you have customized `PATHEXT`, use `.\regedit2.com --help` to select the launcher explicitly. Running `regedit2.exe` directly starts the graphical app, so the prompt can reappear before the output.

Redirect output to a file or pipe to get UTF-8 text.

```powershell
.\regedit2 --help > regedit2-help.txt
$version = .\regedit2 --version
```

From **Run** (Win+R), use `regedit2.exe --help` or `regedit2.exe --version` to open a separate window. In the help window, use the button beside an example to copy it or **Copy** at the bottom to copy the full reference.

### Search from the terminal

Run `regedit2 find <path> <query> [--32 | --64] [--format text|json|links]` to search without opening a window. Use the same [query syntax](#typed-query-examples) as in the editor. To see the syntax in the terminal, run `regedit2 find --help`.

```powershell
.\regedit2 find 'HKCU\Software' 'proxy match:names'
.\regedit2 find 'HKLM\Software' 'modified:24h' --32 --format links
.\regedit2 find 'HKCU\Environment' 'TEMP match:names' --format json | ConvertFrom-Json
.\regedit2 find --clipboard 'activity:edited within:7d'
```

Give a key path, a key link, `Computer`, or `--clipboard` as the first argument after `find`. A view in a link takes precedence over the command-line view. The second argument is always the query, even when it starts with `--`. Put options such as `--32` and `--format` after the query.

Use `--search` to open results in the editor or `--find-dialog` to choose criteria interactively. If you launch `regedit2.exe find` from Run or a shortcut without a console or redirected output, the search opens in the editor.

Results go to standard output after the scan. Redirected output is UTF-8. Warnings and errors go to standard error.

- `text` (default) prints one key path per line. A value match adds a tab and its name. A trailing tab identifies the unnamed value. Control characters are escaped.
- `json` returns an array of objects with `path`, `view` (32 or 64), `valueName` and `match` (the matching excerpt). A key has a `null` value name and the unnamed value has an empty name. The excerpt can contain registry data or notes.
- `links` prints one `regedit2://` link per match, preserving the view and value name. This format requires a local scope. Results that cannot be opened are skipped with a warning.

Check `$LASTEXITCODE` in PowerShell or `%ERRORLEVEL%` in Command Prompt.

| Code | Meaning |
| --- | --- |
| `0` | Search completed, including a search with no matches (`[]` in JSON). |
| `1` | Search or output failed. |
| `2` | Invalid arguments, scope or query. A missing starting key returns this code even for an activity search. |
| `3` | Results are incomplete. Check standard error for skipped items or the 100,000-match limit. |
| `130` | Canceled with Ctrl+C. Discard any partial output. |

### Open multiple tabs from the command line

Put `--tab` between locations to open them in one window. Tabs open in the order you specify, with the last tab active. Each tab takes one path or link and defaults to the 64-bit view.

```powershell
.\regedit2.exe 'HKLM\SOFTWARE' --32 --tab --64 'HKLM\SOFTWARE'
.\regedit2.exe --32 'HKCU\Software\My App' --tab 'regedit2://HKLM/Software'
```

The first command opens both views of the same key. In the second command, `--32` applies only to `My App`. The link opens in the 64-bit view.

If you leave a tab empty, omit `--tab` between paths, or use both `--32` and `--64` in one tab, the app shows a startup notice and opens **Computer** without opening any of the requested tabs.

### Choose a window from the command line

```powershell
.\regedit2.exe --new-tab 'HKCU\Environment' --value TEMP
.\regedit2.exe --new-tab 'HKLM\Software' --32 --tab 'HKLM\Software' --64
.\regedit2.exe --new-window 'HKCU\Software' --search 'proxy match:names'
```

Choose a window once per command. The choice applies to every tab. Use `--tab` between locations.

- `--new-tab` appends the requested tabs to the most recently active available editor window and brings it forward. Existing tabs stay open. The last new tab becomes active. With no location, it works like Ctrl+T.
- `--new-window` opens a separate window. With no location, it opens **Computer**. You can also use it with `--workspace` or `--preview`, which require their own window.
- Without either option, launches work as before. A path opens in a separate window, and launching without arguments follows your startup setting.

Window reuse requires the same executable, profile, Windows session and access level. Windows that are closing or showing a dialog are skipped. If no window is available, `--new-tab` opens a new window with the requested tabs, or **Computer** if you supplied no location.

### Open a location from the clipboard

Copy one registry path or `regedit2://` link, then use `--clipboard` in place of a path. A link can select a named or default value and specify its own registry view.

```powershell
.\regedit2 --new-tab --clipboard
.\regedit2 --clipboard --32 --tab --clipboard --64
```

The second command opens both views of the same copied path. An explicit `view` in a copied link takes precedence over `--32` or `--64`. Registry Editor reads the clipboard once per launch, even when forwarding tabs to an existing window. Empty, unreadable, multiline or invalid input produces a startup notice. Clipboard text cannot supply command-line switches.

### Select a value from the command line

Use `--value` followed by a name to select a value when the key opens. Use `--default` for the unnamed **(Default)** row, even if it has no data. Each tab can select one value.

```powershell
.\regedit2.exe 'HKCU\Environment' --value TEMP
.\regedit2.exe 'HKCU\Control Panel\Desktop' --value 'Wallpaper' --tab 'HKCR\.txt' --default
```

Names are matched without regard to case. Quote names containing spaces. For names starting with `--`, use the equals sign, as in `--value=--tab`. A literal `--value '(Default)'` selects a named value called `(Default)`.

Selection opens no editor and makes no registry changes. If a named value is missing, the key still opens. Supply a hive or key for each selection. The **Computer** and remote server overviews have no values.

### Inspect a value from the command line

Use `--inspect` followed by a name to select the value and open the [Value inspector](#inspect-a-value) dialog, even when the detail panel is visible. Use `--inspect --default` for the unnamed value. For a name that starts with `--`, use the equals sign, as in `--inspect=--tab`.

```powershell
.\regedit2.exe 'HKCU\Environment' --inspect TEMP
.\regedit2.exe 'HKCR\.txt' --inspect --default
.\regedit2.exe 'HKCU\Software' --tab 'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion' --inspect CurrentBuild
```

Each tab can have one selection or inspection. The dialog opens once when you first view that tab. Closing it leaves the value selected. If the value is missing or the default is unset, the key opens with a notice. Successful inspections appear in **Recently inspected** if you enabled inspection recording.

### Open the Find dialog

Use `--find-dialog` to open **Find in registry** with an empty query. Without a location, the dialog starts at **Computer**. Supply a key to search that key and its subkeys in the selected registry view.

```powershell
.\regedit2 --find-dialog
.\regedit2 'HKLM\Software' --32 --find-dialog
.\regedit2 --new-tab --clipboard --find-dialog
```

The dialog opens once, when you first view its tab. Choose **Find** to start the search or **Cancel** to keep browsing. Use a key path or key link for this command. Put value selections, inspections and other investigations in separate tabs.

### Start an investigation from the command line

Give each tab a registry path or link and one investigation command. Investigations start immediately, including those in background tabs. Each uses its tab's registry view.

```powershell
.\regedit2.exe 'HKCU\Software' --search 'proxy match:names'
.\regedit2.exe 'HKCU\Environment' --watch --value TEMP
.\regedit2.exe 'HKLM\Software' --32 --usage
.\regedit2.exe 'HKCU\Software' --anomalies --tab 'HKCU\Environment' --watch
```

- `--search` takes the same query as the search box, including filters such as `modified:24h`. Quote queries containing spaces. Use `--search=--text` for a query starting with `--`.
- `--anomalies` checks the branch for unusual entries. Both search commands open results in the bottom panel. Use `Computer` to search across hives.
- `--watch` monitors a local branch until you stop the watch or close the window. To watch just one value, add `--value` and its name, use `--default`, or supply a value link.
- `--usage` opens a Registry Usage tab and scans the specified hive or key.

Only `--watch` accepts a value selection. Use a separate tab for `--inspect`. Links alone never start investigations.

### Preview a registry file from the command line

```powershell
.\regedit2.exe --preview '.\My changes.reg'
.\regedit2.exe --32 --preview 'C:\Backups\Settings.reg'
```

`--preview` works with both installed and portable versions. It opens one `.reg` file in the preview editor with a **Computer** window behind it. Closing both windows without browsing leaves your saved session unchanged. If you navigate to a key or leave another registry tab open, Registry Editor saves the tabs as usual.

Relative paths start in the directory where you run the command. You can add `--new-window` and choose `--32` or `--64`. The default is 64-bit.

Opening the file makes no registry changes. To apply changes, [review the file](#preview-and-import-a-registry-file), choose **Import…**, and confirm the target.

### Open a workspace from the command line

```powershell
.\regedit2.exe --workspace 'Windows Explorer'
```

Use `--workspace` with the name of a [saved workspace](#save-and-reopen-a-workspace). The only other option it accepts is `--new-window`. Names are case-insensitive. Quote names containing spaces. For a name starting with `--`, use the equals sign, as in `--workspace=--lab`.

The workspace opens with its saved tabs and registry views for this launch only. Your startup setting stays the same. Closing the window without navigating or changing its registry tabs leaves your previous session intact. Saved searches open without running, and watches stay off.

Registry Editor asks before connecting to remote computers. If you decline, the window stays at **Computer**. A missing workspace or one that contains only watches also leaves **Computer** open and shows a warning.

### Links from other apps

Run the executable once from the location where you intend to keep it. This registers `regedit2://` links for your Windows account. You can then open a **local** key from Run, a browser, or PowerShell.

Right-click a local key in the tree or a single key or value in the list and choose **Copy as link**. The link includes the registry view and, for a value, its name. It never includes value data. Anyone who opens the link sees the corresponding location on their own computer.

```powershell
Start-Process 'regedit2://HKCU/Software/Microsoft'
Start-Process 'regedit2://HKEY_LOCAL_MACHINE/SOFTWARE?view=32'
Start-Process 'regedit2://HKCU/Environment?value=TEMP&view=64'
Start-Process 'regedit2://HKCR/exefile?value='
.\regedit2.exe 'regedit2://HKCU/Software/My%20App'
```

Add `?value=TEMP` to select the value named `TEMP`. Use `?value=` for the unnamed **(Default)** row, or `?value=(Default)` for a value literally named `(Default)`. Omit `value` to open just the key. Following a value link selects the row without opening the inspector or writing to the registry. If the named value is missing, the key still opens.

You can specify `view=32` or `view=64` and `value=` once each, in either order. Join them with `&`, as in `?view=32&value=Theme`. A link's view takes precedence over that tab's `--32` or `--64` switch. When the link already specifies a value, omit `--value`, `--default`, and `--inspect` for that tab.

Separate key names with `/` or `\`. Encode each key name and the value name separately. Use `%20` for a space, `%23` for `#`, `%3F` for `?`, `%25` for `%`, and `%2F` for a slash. In a value name, encode `&` as `%26` and `=` as `%3D`. A plus sign stays literal. For example, `?value=A%26B%20Settings` selects `A&B Settings`.

Use `regedit2://Computer` for the hive list. Only hives and keys can have values. For another computer, use a [remote path](#connect-to-a-remote-registry).

### Taskbar Jump List

Right-click the taskbar icon to open a **New window**, request a **New administrator window**, or open a favorite in its saved registry view. Removing a favorite from the Jump List hides that shortcut. The bookmark stays in the app. Delete and add the bookmark again to restore the shortcut. Windows controls how many entries it displays.

<a name="features"></a>

## Browse and edit

### Navigate tabs, windows, and history

- Press Ctrl+L to edit the address. Suggestions include open tabs, favorites, and recent locations. Type `?` to search, `>` to run a command, or `*` to find favorites. Breadcrumb menus let you filter child keys, ancestors, and hives by name. To keep the full path visible, enable **Settings > Toolbar > Always show address as text**.
- Each tab has its own history. Right-click **Back** or **Forward** to revisit a location in its original registry view. Alt+Left/Right and the mouse back/forward buttons move through history. Backspace goes back in the list or selects the parent in the tree. **Go to HKCU / Go to HKLM** (Ctrl+Shift+H) opens the same subkey path in the other local hive if it exists.
- Middle-click a key, value, favorite, note, or search result to open its location in a background tab. Middle-click a tab header to close it. Right-click a tab (Shift+F10) to duplicate a registry tab or close a group of tabs. Ctrl+Shift+T reopens the most recently closed registry tab. Each window remembers up to 20 closed registry tabs.
- As you drag a tab, the preview beside the pointer shows what will happen when you release it. Press Esc to cancel.
- Drop inside another window’s highlighted area to add the tab at the end of the main tab row. On a tab row, the vertical marker shows where the tab will land. Hold the pointer near either end of the row to scroll to hidden tabs.
- Drop anywhere else, including over another app, to give the tab its own window. You can also right-click the tab and choose **Move tab to**.
- You can move registry tabs, Settings, Favorites, Notes, Change journal, Watches, search results, Saved searches, Workspaces, and Registry Usage. Change journal, Watches, and search results can also move to or from a visible bottom tab row.
- Moving a results tab keeps its filter, selection, and scroll position. A running search continues in the new window, where you can see new matches and cancel the search.
- Settings keeps your section, search text, filter, and scroll position. If the destination already has Settings open, the incoming tab replaces it.
- In **Settings > General > Windows & tabs**, enable **Ask before closing a window with multiple tabs** if you want confirmation. Bottom-panel tabs count toward the total.

Drag the tree divider to the left edge to give the list the full window width. You can also hover over the tree or tap in it to reveal **Hide navigation pane** in the upper-right corner. To restore the previous width, choose **Show navigation pane** at the left of the status bar. If the status bar is hidden, the button appears before **Back** in the address bar row. Alt+L toggles the pane in either layout. Each tab remembers its own layout.

Select **Computer** or a server name above the hives to see its available hives. Whole-computer searches, exports, and printouts traverse `HKLM` and `HKU` once in the chosen view. Select an alias such as `HKCU` to work with it directly. Choose a hive or key before editing permissions, capturing a branch, or starting a watch.

### Filter and select rows

Type with the registry list focused, or press Ctrl+Alt+F, to filter the current key. Esc clears the filter. Navigating to another key resets it. For a search that includes subkeys, use Ctrl+F. [Search the registry](#search-the-registry)

- The list shows values by default. Under **View**, turn on **Show keys in list** to include subkeys alongside values. **Show parent location (..)** adds a row for going up one level. From a hive, it goes to Computer. **Automatically sync tree** makes the tree follow navigation. **Sync tree to current key** reveals the location once. **Value preview** adds a footer for the selected value.
- Right-click a column header (Shift+F10) to choose columns or move them left or right. Drag headers to reorder them and dividers to resize them, or focus a divider and press Left/Right. Column selection and order apply across browser tabs. Each tab keeps its own widths and sort direction. Sorting keeps the parent, keys, default value, and named values in separate groups.
- **Key last modified** is a key timestamp. All values in a key share it. F5 refreshes it. **Children** counts immediate subkeys and stored values, **Size (bytes)** measures value data, and **Link target** shows the destination of a local registry link or the contents of a `REG_LINK` value.
- Use checkboxes or drag a selection rectangle to select several rows. The status bar shows selected and filtered row counts. Right-click a selected row to act on the selection. Actions in the list’s **See more** menu, such as **Permissions…** and **Export…**, target the current key.

### Create, copy, or edit an item

1. Choose **New** (Ctrl+N in the list) to create a key or value. Double-click a value to edit it, press F2 to rename it, or Delete to remove the selection. With no list row selected, F2 and Delete leave the current key alone.
2. Choose the editor for the data. For `REG_MULTI_SZ`, enter one string per line and omit empty lines. A string or expandable string opens on one line unless it already contains line breaks. Enable **Allow line breaks** for multiline text or paste. Enter submits a single-line field and inserts a line break in a multiline field. DWORD and QWORD editors show decimal and hexadecimal interpretations. **Apply conversion** accepts a recognized numeric literal or matching `.reg` data in the chosen type and base.
3. Save the edit. The editor checks an existing value against the version you opened before writing, renaming, or deleting it. Another process can still change it between the check and the write.

Ctrl+C copies the selected tree key or a single stored item in the list. Ctrl+V pastes into the focused tree key or the current list key and asks for a name. The source and destination must share a computer and registry view. Paste requires a new name and rejects copying a key into itself or a descendant. A failed key copy can leave a partial destination.

**Duplicate value…** makes a copy in the current key, including a stored default value. It preserves the type and exact bytes and leaves the clipboard available. Ctrl+Shift+C copies only the path. **Copy path as…** offers **PowerShell drive path** for local `HKLM` and `HKCU`. For any local hive, choose **PowerShell provider path** or **Key heading in a .reg file**. The latter puts the key path in square brackets. These are literal paths. Select the corresponding registry view in the receiving tool and quote paths as needed.

Choose **Copy as link** to [link to a local key or value](#links-from-other-apps), including the **(Default)** row even when unset. To link to the current key regardless of selection, right-click empty space in the list or open **See more** and choose **Copy current key as link**. Copying a link leaves the last registry item available for Ctrl+V in Registry Editor.

### Edit raw bytes

Any registry value can be opened in the hex editor, including uncommon types and malformed data. Edit in the hex or ASCII pane and use F6 to switch between them. Ctrl+G jumps to an offset and Ctrl+End goes to the end to append.

Ctrl+V inserts at the caret or replaces the selection. **Paste overwrite** (Ctrl+Shift+V) preserves the length. Paste two hexadecimal digits per byte. Spaces and line breaks are optional. A comma-separated byte list or matching `.reg` hex literal offers **Apply conversion** before changing the bytes. Ctrl+Z and Ctrl+Y undo and redo edits to the draft.

### Undo a registry edit

With the tree, list, or command bar focused, Ctrl+Z and Ctrl+Y undo and redo committed edits made in that tab. Text fields have their own Undo history. Deleting several items is one step. A new edit clears Redo. Duplicated, reopened, and restored tabs start with empty histories.

Undo checks the entire action for conflicting edits. If blocked, choose **Show in Journal** to inspect the reason. Key operations ask for confirmation, and a partial failure stops the history chain. Recreating a key restores its owner, group, and access rules. Auditing entries and other metadata require separate recovery. The journal retains recorded edits after a tab closes. [Review or revert an edit](#review-or-revert-an-edit)

## Search the registry

Press Ctrl+F and enter a query to search the current key and its subkeys. Use Ctrl+Shift+F for **Advanced search**, where you can choose the scope, fields, value types, activity, and key last-write date. If you hide the separate search box in Settings, Ctrl+F opens search in the address bar. Prefix a query there with `?`, for example `?modified:24h`. In Advanced search, enter value type names or numeric codes separated by commas to limit the scan.

### Read and save results

Each search opens a results tab in the bottom panel. Matches appear as the scan progresses. The result tab’s filter searches the names, paths, and displayed data already found. Its count shows visible and total matches. **Search scope** shows what was scanned, and the search reports skipped keys. A scan stops at 100,000 matches.

Press Enter or double-click to visit a match. **Open in new tab** opens it in the foreground, and middle-click opens it in the background. F3 advances through the active result set in its displayed filter order. Searches keep up to 16 MiB of full value data alongside compact previews. **Inspect current value** reads the latest value from the registry.

To keep the results visible while you browse matches, drag either the results tab or its registry tab into another window. Press Enter or F3 in the results window to update the linked registry tab without moving keyboard focus. If you close that registry tab or browse elsewhere in it, opening a match creates a new registry tab in the results window.

When search results are the only tab in a window, choose **Show in panel** or right-click the tab and choose **Return to browser window**. The results appear below the linked registry tab, even if you moved it to another window. The empty results window closes. If the link is gone or the window has other tabs, **Show in panel** docks the results in the current window.

**Cancel search** keeps the matches found so far. **Run search** starts a fresh scan. **Save search** keeps the scope, registry view, query, and filters. Reopen it from **Tools > Saved searches**. Hiding the panel lets scans continue. Closing a search tab cancels its scan.

### Filter by activity or date

- Under **Match text in**, select key names, value names, data, or notes. A match in any chosen field counts. A note match opens the corresponding key or value.
- **My activity** finds values you edited, explicitly inspected, or either. Enable inspection recording in **Tools > Recently inspected** before using the inspected filter. Leave **Find what** empty to search by activity alone.
- **Key last modified** filters by local time. Choose the last hour, 24 hours, 7 days, 30 days, or a custom range. A date-only search shows keys by default. Value matches use their containing key’s timestamp.

### Typed query examples

| Query | Finds |
| --- | --- |
| `proxy` | Key names, value names, or value data containing `proxy` |
| `proxy match:names` | Values whose names contain `proxy` |
| `proxy match:keys,names` | Key names and value names containing `proxy` |
| `driver timeout match:notes` | Keys and values with saved notes containing `driver timeout` |
| `proxy match:keys,names,data,notes` | Matches for `proxy` in key names, value names, value data, or saved notes |
| `activity:edited` | Values you edited in Regedit |
| `activity:inspected within:12h` | Values you explicitly inspected in the last 12 hours |
| `activity:either within:7d` | Values you edited or inspected in the last 7 days |
| `modified:24h` | Keys last modified in the last 24 hours |
| `modified:2026-11-01..2026-11-22` | Keys last modified from November 1 through November 22, 2026 |
| `modified:2026-11-01..` | Keys last modified on or after November 1, 2026 |
| `modified:..2026-11-22` | Keys last modified on or before November 22, 2026 |
| `proxy activity:either within:7d modified:30d` | Values matching `proxy` that you edited or inspected in the last 7 days, in keys last modified in the last 30 days |
| `"activity:edited"` | The literal text `activity:edited` in names or data |

Use `match:` with comma-separated fields and no spaces. The defaults are `keys,names,data`. With `activity:`, use `names`, `data`, or both. Add `within:` in hours (`h`) or days (`d`) to limit the activity window. The relative `modified:` presets are `1h`, `24h`, `7d`, and `30d`. Custom date ranges include both endpoints in local time.

### Look up a key on the web

Right-click a single key or value and choose **Search the web**. The query contains the key path and, for a value, its name (`(Default)` for an unnamed value). The app omits value data and the remote computer name. Under `HKEY_USERS`, it replaces user-SID segments beginning with `S-1-5-21-` with `<SID>`. Well-known hives such as `.DEFAULT` keep their names.

**Settings > Registry browser > Web search** offers Bing (the default), Google, DuckDuckGo, and a custom HTTP or HTTPS URL containing `{query}`. The app opens the URL in your default browser with the search terms encoded.

## Investigation tools

### Find anomalous entries

From the registry browser choose **Find anomalies…**, or type `>` in the address bar and find the command. Choose **Current key and subkeys** or all hives, then **Scan**. The read-only scan reports malformed value data, unusual names, broken registry links, and VirtualStore copies. Checks for embedded NUL characters in key names are available on local branches.

Results open in a search tab. Open a navigable match to inspect it in its original registry view. Entries whose names contain an embedded NUL can be reported even when their paths cannot be opened. Canceling the scan keeps the findings collected so far.

### Find which subkeys store the most data

Right-click a key and choose **Registry Usage**. It ranks subkeys by the bytes stored in their values and reports recursive key and value counts. Double-click a subkey to drill down. Use **Back**, **Forward**, or **Up** to navigate the results, **Rescan** to refresh them, or **Open in browser** to visit the displayed branch. The same command on a subkey’s context menu opens that subkey. **Partial totals** indicates that some branches could not be counted.

### Inspect a value

Select a value in the registry list and press Ctrl+I or choose **Inspect value…**. Alt+P toggles the detail panel. When open, it follows your selection. With the panel closed, Inspect opens a dialog. An unset default value is labeled **(value not set)**.

- For text, focus **Value data (full contents)** and press Ctrl+A, Ctrl+C to copy it. DWORD and QWORD values show decimal, hexadecimal, and bit representations. A short list preview still lets you copy or export the full value.
- Choose **Interpret** to read a byte range as text, a number, a Windows or network-order GUID, a Unix timestamp, or FILETIME. Set the offset and count, up to 65,536 bytes per range. **Raw** opens all bytes read-only with that range highlighted.
- **Reveal in File Explorer** opens a local file or folder named by a `REG_SZ` or `REG_EXPAND_SZ` value. The value must contain a complete drive-qualified path. Surrounding quotes and local environment variables in expandable strings are supported.
- The panel also shows value notes and matching shared notes. **Open key note** opens a note on the containing key. [Add notes to keys and values](#add-notes-to-keys-and-values)

### Snapshots and comparison

To see what a setting changes, capture the branch before changing the setting, then compare it with the live registry.

1. Select the key and choose **Snapshots > Capture branch snapshot…**. Save the `.regsnap` file before making the change.
2. Choose **Compare last used snapshot with registry**, or **Compare saved snapshot with registry…** after restarting the app. Regedit reads the original branch in its recorded registry view.
3. Select a difference to see the before-and-after types, data, and raw bytes. Under **Selected target**, Ctrl+A, Ctrl+C copies the full address and value name. **Export selected** writes a `.reg` patch. **Reopen last comparison** keeps the result available until the tab closes.

A snapshot includes empty keys, default values, unknown types, and the original value bytes. It stores the source computer, view, and capture time. Permissions and key timestamps require a different backup. Captures read over time, so pause concurrent writes if you need a stable baseline. Snapshot files contain unencrypted registry data and have a 256 MiB limit.

Missing branches appear as deletions. An unreadable branch stops comparison. Esc cancels capture or comparison. Local snapshots belong to their source computer. Opening a remote snapshot asks for confirmation before connecting with Windows credentials.

For a deleted key, include all its descendant differences in the patch. Importing that deletion removes the subtree. A `.reg` file has no registry-view selector. Use the `reg.exe import FILE /reg:32` or `/reg:64` instruction included in the exported patch.

### Watch a key or value

1. On a local key, choose **Watch this branch**. On a value, choose **Watch value**. You can also use **New watch…** in Watches. Check the target and registry view, then start the watch.
2. Select an observation to compare its timestamp, type, and before-and-after bytes. **Compare raw bytes** shows the first changed offset. Choose **Inspect full value** to examine either side or **Copy bytes as hexadecimal text** to put two digits per byte on the clipboard. The same comparison is available in the journal.
3. **Pause viewing** lets you read earlier observations while capture continues. **Follow latest** returns to the newest change. **Stop watching** keeps the observations. **Restart** takes a new baseline, and **Remove** discards a stopped session.

Watches belong to the window and continue when you close their panel or tab. Events within a 125 ms sampling interval can coalesce. Windows does not identify which process made the write. A watch ends if the target is deleted, access is lost, or it reaches 10,000 observations.

### Review or revert an edit

Open **Tools > Change journal** to see edits made through Regedit. A completed key or value edit shows its original and final state. Select one completed edit and choose **Revert edit…**. Regedit checks the current data and later edits before applying the revert, then records the revert as a new entry. Another program can still write to the registry during a revert.

- Follow links on an entry to its original, revert, or blocking edit. **Archive edit** hides an entry from the active list. **Archive all edits** applies across locations and filters. Under **History filters > Archived**, choose **Unarchive edit** to bring it back. Archived entries still participate in conflict checks.
- Later changes to the same data, permissions changes, imports, and hive operations can block a revert. Local checks recognize aliased hives and shared 32-bit and 64-bit keys. Remote checks can block changes when Windows cannot establish that the keys are independent. If a journal file is damaged, readable entries remain available, but automatic revert requires the complete history.
- If the journal is busy for three seconds, the waiting edit stops before writing. Retry after the other operation finishes. Each edit has a 64 MiB limit across the before- and after-states. If the known size exceeds that limit, the edit stops before writing. A failure to save the final state after a write leaves an incomplete entry with its original state for inspection.
- Each journal file is limited to 256 MiB. Standard and administrator windows keep separate histories. [Journal storage and diagnostics](#journal-storage-and-diagnostics)

### Copy changes as a script

Select snapshot differences, journal entries, or watch observations and choose **Copy PowerShell script** or **Copy reg.exe script (.cmd)**. The PowerShell script preserves raw bytes, uncommon types, remote targets, and the registry view. Save the `reg.exe` version as a UTF-8 `.cmd` file. Regedit directs you to PowerShell when `reg.exe` cannot represent the data exactly.

Copying a script puts it on the clipboard. Review it before running it. It applies the selected after-state without the journal’s conflict checks.

## Agent chat (preview)

Open a local key in a standard-access window. Press Ctrl+Shift+J to focus the chat box, or type `@agent What does this key configure?` in the address bar and choose **Send to Agent chat**. Agent chat is unavailable in administrator windows.

### Connect an agent

1. Install and sign in to GitHub Copilot CLI, Codex, or Claude Code. Open **Settings > Agents** to check detection or enter an executable path. Codex and Claude Code use an Agent Client Protocol (ACP) adapter. Choose **Set up adapter** in chat if prompted. You can also configure a custom ACP agent.
2. Choose **Test connection** to check the executable, authentication, and model. This sends a short test prompt and may use your provider’s quota. The built-in agents also offer **Bring your own key (BYOK)** settings for compatible endpoints.
3. Start a new chat and select an agent. Use the model button below the message to choose a model and, when supported, reasoning effort. If the agent rejects a model, select another and resend the saved draft.

By default, Enter starts a new line and Ctrl+Enter sends the message. Change this in **Settings > Agents**. You can also save instructions for all agents or for an individual agent.

### Choose what to share

The dashed tag above the message follows the current key. Click it to keep a reference when you navigate away. Drag keys from the tree or list, or use **+** to attach a registry key or a text file. Right-click a key tag to change its scope, copy the path, or open the key in another tab.

**Settings > Agents > Registry access** defaults to **Ask before expanding**. If the agent needs more access, check each path and choose **This key** or **This key and its subkeys**. You can allow access once, allow it for the chat, or deny the request. **Stay within context** limits reads to the supplied context. Use **+ > Read entire local registry** for a single chat or **Allow all local registry reads** for all agents. These grants cover accessible local keys in both registry views.

Use a trusted agent. The selected provider can receive your prompts, attached file contents, and registry data returned by the tools. With a key selected under `HKCU`, turn on **+ > Use registry notes** to let the agent search notes and draft a note for you to review and save. Registry Editor’s access settings govern its own tools. A custom agent runs with your Windows account’s permissions.

### Review a proposal

For example, select a test key under `HKCU` with a DWORD named `RetryDelayMs` and ask the agent to change it to `3000`. Choose **Review changes** in the reply and compare the old and new data. Closing the preview leaves the registry unchanged. Choose **Apply proposal…** and confirm to write the changes.

Registry Editor’s agent tools can propose up to 16 edits to existing string, expandable string, DWORD, or QWORD values in the selected local `HKCU` branch and view. A proposal can also rename the selected key. Use **By key** to inspect a single key or **All changes** to see edits grouped by path. Value edits run first, followed by the rename. Check both paths and any values that refer to the old path. Renaming a key does not update references automatically.

If the proposal is out of date, request a fresh one. If an operation fails after some edits have succeeded, check the change journal before retrying. You can save a value-only proposal as a `.reg` file. The file format cannot express a key rename.

### Reopen or share a chat

Use **Chats** to resume a conversation in any window after a restart. Drafts and proposals stay with the chat. The source-tab shortcut works while the original tab is open or restored. Click the title to rename a chat. Use **Copy conversation** or **Save conversation as…** to export Markdown. Review the export for private paths, values, and notes before sharing it.

## Organize your work

### Favorites and folders

Press Ctrl+D or click the address star to bookmark a key. Choose the name, folder, and registry view in **Add favorite…**. In the tree or on a single selected key row, Ctrl+D uses that key. Otherwise it uses the current location. Using it again removes the bookmark. Favorites keep their computer and registry view.

- Open **Tools > Favorites** or press Ctrl+Shift+O. Click a favorite or press Enter to visit it. Pin the sidebar to keep it open while navigating, or use **Open in tab** for the full organizer. Ctrl+Shift+B toggles the optional Favorites bar. Settings also offers a Favorites dropdown on the toolbar.
- In the organizer, **New folder** and **Add favorite…** use the selected folder. Use **Move to folder…**, drag and drop, or move siblings up and down to organize them. Removing a folder shows how many bookmarks it contains and leaves the registry keys untouched.
- Ctrl+F in Favorites searches across folders and shows the folder path for each match. F2 renames the selected bookmark. Open **Details**, focus its name or path, then press Ctrl+A, Ctrl+C to copy it in full.
- In address suggestions, select a favorite and use **More actions** or Shift+F10 to show it in the organizer or remove it. Pressing and holding the row also opens its menu.

### Add notes to keys and values

Choose **Notes for this key** on a branch, or right-click a value and choose **Add note** or **Edit note**. Selecting a note marker opens its editor. Notes belong to the computer and registry view. The sidebar and the Notes organizer share the current draft.

Notes save after a one-second pause, when switching notes, and before the window closes. Ctrl+S saves immediately or retries a failed save. **Delete note** asks for confirmation. Clearing the text also removes a saved note, and Undo can restore it while the draft is open.

To reuse a value note, choose **Show on matching values**, select a branch, and choose **Save scope**. It applies to values with the same name in that branch and its subkeys. You can also require the same registry value type or byte length. **Notes organizer** searches by name, path, or note text. From a result, open the target, edit the note, or copy its path.

### Save and reopen a workspace

A workspace stores up to 64 tabs, searches, and watch definitions. Open **Tools > Workspaces** to save or reopen one. Saving with an existing name updates that workspace.

You can also [open a workspace from the command line](#open-a-workspace-from-the-command-line) or a shortcut.

**Open workspace** lists its targets first. **Add workspace** keeps the tabs you already have. **Open in new window** restores it separately. **Replace browser and search tabs** keeps tool tabs, note drafts, and existing watches. Select **Start saved searches and watches** to run them immediately. Existing watches on the same target are reused. Earlier watch observations stay in their original window.

### Arrange tools and appearance

Use **Tools** from the toolbar or application menu. Favorites and Notes open in the right sidebar (F9). Searches, Change journal, and Watches use the bottom panel (Ctrl+J). Each search gets its own tab. Hiding a panel preserves its tabs and their work.

Resize a panel by dragging its inside edge, or focus the edge and use the arrow keys. **Open in tab** or **Open in main tab** expands the current tool or result set. **Show in panel** returns it with the same selection. Esc dismisses the active panel and returns focus. **Recent notifications** in the application menu reopens progress messages and follow-up actions.

### Choose an app language

Press Ctrl+, to open **Settings**. Under **General > Appearance > App language**, choose a language by its native name. Your regional formats stay the same.

Choose **Restart now** to close the windows in this instance and reopen Registry Editor in the new language using your **On startup** setting. Choose **Later** to keep working in the current language until the next launch.

**Use Windows language** follows your Windows display language and falls back to English. You can also choose English explicitly to compare wording.

### Review a translation

The 0.4.0 preview includes machine-assisted translations. Close other versions before trying it. The portable and installed versions share [settings](#journal-storage-and-diagnostics). Reopen your usual version after testing to restore its [`regedit2://` links](#links-from-other-apps).

You can check the following without editing the registry.

1. Search Settings for the words you would use for *theme* or *list spacing*. Try a narrow window and look for labels that get cut off.
2. Select a key and read its context menu. Compare the terms for keys, subkeys, and values. Press Esc to dismiss the menu. Press Alt+L to hide the tree, check the tooltip on the restore button, then press Alt+L again.
3. To check an error message, save a text file containing only `test` as `translation-check.reg`. Drag it onto a standard Registry Editor window. Read the message in **Problems**, then close the preview without importing.

When reporting a problem, include the language and region, the build shown under **Help and about** (F1), where you saw the text, the current wording, and your suggested replacement. For layout issues, include a cropped screenshot with any private names, paths, and data removed.

### Search Settings

Press Ctrl+, to open **Settings** and start typing to search. Select a section on the left, or use the section list at the top in a narrow window. Choosing a section clears the search. Each window keeps its own search and section selection.

Press Ctrl+F to return to the search box. Pressing Ctrl+, in Settings also selects your current search text. Search looks at page names, headings, setting names, descriptions, and built-in choices. For example, `preview only` finds the default view for registry files. Matching words appear in bold.

If the search finds no results, Settings checks for typos and abbreviations. Try `theem` for **App theme** or `fnt` for font settings.

Results are grouped by heading. Change switches, dropdowns, and sliders directly in the results. If a setting is disabled, search also shows the switch needed to enable it. For example, `parent key` shows **Show keys in list** when keys are hidden. Select a heading to see the whole group, or select a card with an arrow to open its full editor. **Back to results** restores your search and filter.

Open the dropdown beside the magnifying glass in the search box and choose **Modified settings** to see preferences that differ from their defaults. Type to narrow the list. Select **Reset** on a card to restore that preference in every window. Choose **All settings** to keep your search and remove the filter. The filter leaves saved content such as favorites, agent instructions, and provider connections alone.

Try `Terminal` to open the page, `Terminal appearance` to jump to that group, or `terminal font size` to go straight to the control. Press Enter in the search box to open the best match. Esc clears the search.

**Settings > General** contains the theme, [app language](#choose-an-app-language), backdrop, list spacing, and window options.

Adjust **List spacing** under **General > Appearance** or **Registry browser > Registry list**. Both sliders change the spacing in registry and tool lists across all windows. From a registry tab, choose **View > List spacing** to go straight to the slider in Registry browser.

**Registry browser** contains the data column font, status bar, and list toolbar. Hiding the list toolbar keeps type-to-filter and Ctrl+Alt+F available. **Registry file editor** controls the default layout and font for `.reg` files.

Right-click the toolbar and choose **Customize** to open **Toolbar**. The page groups address and search options, navigation buttons, favorites, and tool buttons. The Forward button defaults to **When available**. You can also hide an individual shortcut from its context menu.

## Data and permissions

Edits are written immediately with the permissions of your Windows account. Choose a backup based on what you need to recover.

| To keep | Use |
| --- | --- |
| Keys and value data to import later | Export a branch as a `.reg` file |
| A branch including its security descriptor | Save a native hive file |
| A baseline for comparing key and value changes | [Capture a `.regsnap` snapshot](#snapshots-and-comparison) |

### Export a branch or load a hive

- For one branch, right-click the key and choose **Export…**. An unreadable key stops a branch export. **Export entire registry…** skips inaccessible branches, notes them in the file, and reports the count. Branch and hive exports replace the destination only after successfully writing the new file. Use a native hive for key names containing line breaks. The print commands can produce a report for a key, a branch, or the whole registry.
- To save a hive, select the branch and choose **Hive > Save hive…**. To mount a saved file, select the root of `HKLM` or `HKU`, choose **Load hive…**, and give it an unused name.
- To detach it, select the mounted key directly under `HKLM` or `HKU` and choose **Unload hive…**. Unloading requires administrator access and flushes changes to the backing file. Hive activity is recorded in the journal and has no automatic revert.

### Preview and import a registry file

After installation, right-click a `.reg` file in File Explorer and choose **Preview in Modern Registry Editor**. On Windows 11, look under **Show more options**. To preview files on double-click, [choose Modern Registry Editor as the default app](#windows-integration). Setup leaves your current default in place.

1. Choose **Import registry file…** or [use `--preview`](#preview-a-registry-file-from-the-command-line) to open a `.reg` file. In a standard window, you can also drop one file onto the main window. In an administrator window, use the menu. The preview reads the file without applying it.
2. Review the source and its parsed keys and values side by side. The preview shows the file’s instructions in order, including deletions, resets, and repeated writes. Select an entry to jump to its line or choose **Open key in registry** to visit the live key. **Problems** (Alt+D) lists errors. Select one or click a gutter marker to jump to it. Resolve all errors before importing.
3. Choose **32-bit** or **64-bit** in the preview’s status bar. Select **Import…** and confirm the target. Windows applies the current source, including unsaved edits. Import leaves the file on disk as it was and records journal activity. An error can leave earlier instructions applied. The journal cannot automatically revert an import.

Import applies to the local registry. When you open Import or **Export entire registry…** from Settings or a tool tab, the most recently active registry tab supplies the target and view. With no registry tabs, the default is the local 64-bit view.

**View layout** switches between **Editor only** (Alt+1), **Editor and preview** (Alt+2, the default), **Preview only** (Alt+3), and **All changes** (Alt+4). Switching views preserves edits and Undo history. In the preview tree, select a key to see its own entries. **All changes** groups entries by key across the file. Select a row and choose **Open key in registry** to visit that key. **File > Settings…** (Ctrl+,) sets the default layout and editor font for registry files.

The **File** menu has **Open** (Ctrl+O), **Reload**, **Save** (Ctrl+S), **Save as** (Ctrl+Shift+S), and **Close** (Ctrl+W). Press Alt+F for the menu’s key hints. Within File, O opens, R reloads, S saves, A opens Save as, T opens settings, and C closes. Ctrl+Z undoes a source edit and Ctrl+Y or Ctrl+Shift+Z redoes it. If a file changed on disk, reload it or save your edits to another file. Opening a different file or closing the window prompts for unsaved changes. The editor preserves encoding and line endings. It accepts files up to 10 MiB in UTF-16 or UTF-8 with a byte order mark, or Windows ANSI.

#### File-supplied follow-up notes

A `.reg` file can describe its purpose and suggest follow-up actions in header comments before the first key. They appear in **About this file**.

```ini
;Title=Registry preview sample
;Description=Preview changes before importing.
;Author=Example
;Requires=ExplorerRestart
```

Directive names are case-insensitive. The last `Title`, `Description`, or `Author` wins. Repeated `Requires` entries are combined. Recognized actions are `ExplorerRestart`, `Restart`, and `Logoff`. Unknown entries are ignored. A successful import displays the file’s suggestions. You decide whether to carry them out.

### Manage permissions and elevation

Right-click a key and choose **Permissions…** to open the native Windows security dialog for its access rules, owner, and auditing settings. The equivalent command in the list toolbar targets the current key. If a local edit is denied, **Open as administrator** opens a separate window at the same key and registry view after the Windows elevation prompt. Your original window keeps its draft. The key’s own permissions still govern access.

### Connect to a remote registry

Remote registry connections are a preview. In the application menu, choose **Network registry > Connect network registry…** or enter a path such as `\\SERVER\HKLM\Software`. The remote computer must be reachable through Windows Remote Registry, and your account needs permission for the keys you want to open. You can browse `HKLM` and `HKU` in the selected 32-bit or 64-bit view.

The connection first uses your Windows identity. If access or sign-in fails, Windows prompts for another account. The server’s hive list lets you open an accessible hive even if the other is restricted. Cancellation takes effect between Windows calls.

By default, the tree checks visible remote keys for subkeys and hides the arrow beside keys that have none. To reduce network traffic, turn off **Settings > Registry browser > Navigation > Automatically check remote keys for subkeys**. You can still expand remote keys manually. Local browsing is unchanged.

Use **Disconnect network registry** when finished. Credentials are held in memory while a tab or operation uses that computer. Closing or navigating away from the last such tab releases the sign-in after its outstanding operations finish. Passwords are excluded from settings. Live-server validation of access failures, disconnects, and journal reverts is still pending.

### Use PowerShell at a key

Right-click a local key in the tree and choose **Open PowerShell here** to open a terminal in the bottom panel. The experimental terminal is off by default. Confirm **Enable terminal** the first time, or enable it under **Settings > Terminal**. Use PowerShell 7 or set its executable path there. Settings also offers an optional Windows PowerShell 5.1 fallback.

In a PowerShell 7 tab, **Show browser key in PowerShell** sends the current local key to the shell. **Show key in browser** opens the shell’s registry location in the browser. Enable **Follow PowerShell** to have the browser follow as you navigate. You can also review a generated script before choosing **Run in PowerShell**. [Copy changes as a script](#copy-changes-as-a-script)

### Journal storage and diagnostics

Settings, favorites, notes, saved searches, and workspaces are stored in `%LOCALAPPDATA%\RegeditModern\settings.json`. Changes to preferences such as the theme, toolbar buttons, and visible registry columns appear immediately in other windows of the same instance. Regedit saves these changes in the background. Separately launched instances pick them up after the save. If another instance saves a different value for the same preference first, Regedit adopts that value, reports the conflict in the window where you edited it, and saves your other changes. If the file cannot be saved, Regedit restores the previous values unless you have already edited them again.

Each window keeps its own tabs and pane sizes. Each registry tab keeps its own column widths and sort order.

Independent edits are combined, and conflicting edits to the same item are reported so you can keep your draft. Restart to see changes to notes, saved searches, and workspaces from another instance. Close older app versions before editing shared settings from multiple windows.

If Regedit reports that it couldn't load your settings, it starts with defaults. Before replacing a damaged file, Regedit saves the original as `settings.json.unreadable.<id>` in the same folder. After recovery, open windows can save their tabs and layouts without restarting.

| Data | Location and scope |
| --- | --- |
| Standard journal | `%LOCALAPPDATA%\RegeditModern\Journal`, for edits made in standard windows |
| Administrator journal | `%PROGRAMDATA%\RegeditModern.AdministratorJournal\<Windows user SID>`, accessible to Administrators and SYSTEM |
| Diagnostic logs | `%LOCALAPPDATA%\RegeditModern\Logs`, shared by standard and elevated sessions for the same Windows account |

Each mode reads and reverts its own history. Administrator journal data is stored unencrypted and protected by Windows permissions. Other administrators can access it. Unsafe ownership, permissions, or redirected paths block the edit before it is applied. Older journal files retain their original location and protections.

Choose **Open logs folder** in Settings to find diagnostic logs. The app keeps the seven newest files and starts a new one daily or at 5 MiB. Logs stay on the computer and contain operation names, exception types, error codes, and call stacks. They omit registry contents, launch arguments, and note text. The app collects no telemetry.

## Keyboard

Press Ctrl+/ or choose **Application menu > Keyboard shortcuts** for the in-app reference. It is also available under **Settings > Help and about**. Text fields keep their editing shortcuts when focused.

### Menus and panels

| Shortcut | Action |
| --- | --- |
| Alt+F | Open the application menu |
| F10 | Focus the application menu button |
| Ctrl+, | Open Settings |
| Ctrl+/ | Open Keyboard shortcuts |
| F1 | Open Help and about |
| Alt+N / Alt+I / Alt+V / Alt+M | New / Filter / View / toolbar overflow |
| Alt+P | Show or close the detail panel |
| Alt+E / Alt+K / Alt+S / Alt+A / Alt+T | Edit address / toggle favorite / start search / advanced search / tools |
| F9 | Open or close the right sidebar |
| Ctrl+J | Open or close the bottom panel |
| Ctrl+Shift+J | Open Agent chat and focus the message box in a standard-access window |
| Esc in the tool panel | Close the panel and return focus |
| F5 / F6 | Refresh / cycle focus through the tree, list, open detail panel, right sidebar, and bottom panel |

### Tabs and navigation

| Shortcut | Action |
| --- | --- |
| Alt+B / Alt+O / Alt+U / Alt+R | Back / forward / parent / refresh |
| Ctrl+T / Ctrl+W | New / close tab |
| Ctrl+Shift+T | Reopen the last closed registry tab |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+L / Alt+D | Edit and select the address |
| Esc while editing the address | Discard the draft and show the current address |
| Alt+Left / Alt+Right / Alt+Up | Back / forward / parent |
| Backspace | Go back in the list, open the parent in the tree, or edit text in a field |
| Ctrl+Shift+H | Open the current key's path in the other local hive, HKLM or HKCU |
| Alt+L | Show or hide the navigation pane |
| Alt+Shift+L | Sync the navigation tree to the current key, revealing it if hidden |
| Ctrl+Shift+P | Open the command palette from a registry tab |

### Search and editing

| Shortcut | Action |
| --- | --- |
| Ctrl+F / Ctrl+Shift+F / F3 | Focus search / advanced search / find next |
| Ctrl+Alt+F | Filter the current key's list |
| Ctrl+C / Ctrl+V in the tree or list | Copy the selected registry item / paste into the focused tree key or current list key |
| Ctrl+Z / Ctrl+Y in the registry tree, list, or command bar | Undo / redo the last committed edit made through this tab |
| Ctrl+Shift+C | Copy the focused key path or the current address |
| Ctrl+I in the list | Inspect the selected value in the open detail panel, or in a dialog when the panel is closed |
| Ctrl+N in the list | Open the New key/value menu |
| Enter / F2 / Delete | Open or edit / rename / delete |
| Esc in a registry tab | Clear the open list filter first. Otherwise cancel result navigation, export, snapshot work or print preparation. |

### Favorites, notes, and PowerShell

| Shortcut | Action |
| --- | --- |
| Ctrl+Shift+B | Show or hide the Favorites bar |
| Ctrl+Shift+O | Open Favorites in the right sidebar |
| Ctrl+S in Notes | Save the current note immediately or retry a failed save |
| Ctrl+D | Add or remove the favorite for the focused tree key, single selected key row, or current location |
| `Ctrl+;` | Open the experimental PowerShell terminal |

See the [development guide](../dev/readme.md) for source builds and prerequisites, or return to the [project README](../../README.md).
