# Split Personality

![Split Personality icon](src/SplitPersonality/Assets/SplitPersonality.png)

**Two panels. One of them is always right.**

A portable two-panel file manager in the spirit of Directory Opus and DirMaster,
built with C# / .NET 10 and Avalonia. Same look, themes, versioning and update
checks as Brain Pending.

## Run in VS Code

Install the .NET 10 SDK and Microsoft's C# extension. Open this folder, select
**Split Personality** in Run and Debug, and press **F5**.

Or from a terminal:

```powershell
dotnet run --project src/SplitPersonality -- "C:\left\folder" "D:\right\folder"
```

Both folder arguments are optional. Without them each panel opens the folder it
had last time (or the fixed folders set in Settings), then your home folder.

## What works

- Two panels side by side. Tab switches panels; drag the splitter to resize, double-click it to split evenly.
- Folders, files and drives. Up past a drive root lists all drives with free space.
  USB sticks, cards and mapped drives show up when plugged in; a panel on a drive that's pulled out goes back to the drive list.
- Phones, watches and cameras that connect over MTP show up in the drive list too, though they have no drive letter.
  Browse them, copy and move files to and from them (F5/F6, drag and drop, paste), rename, delete and make folders.
  Their copies run in Windows' own copy window, which also asks about names already there.
  Files on a device open from a copy; devices have no Recycle Bin, so deleting there is for good.
- Tabs, when you want them. A panel shows no tabs until it has two: Ctrl+T, the toolbar's new tab button,
  or "Open in a new tab" on a folder's right-click menu. Ctrl+Enter opens every picked folder in new tabs after this one,
  staying where you are; past 10 at once it asks first (Settings > Panels, 0 never asks). Each tab keeps its own folder, history and sort.
  Click a tab to pick it, drag it along the strip to move it, middle-click or Ctrl+W (or Ctrl+F4) to close it (the tab you used before it comes back), Ctrl+Tab to move
  between them. Right-click a tab to move it to the other panel, history and all. Files dropped on a tab go into its folder, the same as dropping them on its list. They go above the list,
  below it, or between the panels on one shared bar, written up and down (Settings > Panels). Tabs are remembered, and swap with their panel.
  Pin a tab from its right-click menu, or right-click blank space in the list (handy with one tab), to keep it on its folder: it moves to the front with
  the other pinned tabs, drags only among them, and Ctrl+W leaves it be. Opening anything else from it goes to a new
  tab, or a new window if Settings > Panels says so.
- A toolbar on each panel: back, forward, up, root of the drive (`\`), locations, the folder box, refresh,
  swap panels and new tab.
  Home, same-folder-in-the-other-panel, new folder, terminal and Explorer buttons can be added, and your own commands.
  Right-click the toolbar ("Customize the toolbar…") to add, remove and reorder buttons in their own window.
- The folder box is editable, and its dropdown (or Alt+Down) lists the last 20 folders.
- Computer (and the drives in the star menu) ends with **Network** and, when WSL has a distro, **Linux**. Network lists
  servers you're connected to, have mapped or opened before straight away; Windows' network discovery takes
  around half a minute, and what it finds joins the list when it's done (kept for five minutes). Linux lists
  the distros, each opening at `\\wsl.localhost\<name>`.
- Network shares open by path (`\\server\share`). `\\server` on its own lists the server's shared folders
  (hidden ones like `C$` left out, as in Explorer; type them in full), and Up climbs from a share to its server.
  A server or share that wants a login brings up Windows' sign-in box, as in Explorer. Running as administrator,
  logins made in your normal session (Explorer's) don't count, so SP asks once for its own.
  Running as administrator, Windows hides drives mapped in your normal session; Computer lists them anyway,
  opening by their share.
- The folder box shows a long path trimmed in the middle (`C:\Users\…\reports\2026`), so the drive and the end both show;
  click in it for the whole path.
- Locations opens one list: the drives (each with a bar showing how full it is, red past 90%; and Network, Linux and phones) on top, then your favorites: add this folder (Ctrl+D adds or removes it), jump to one, or "Edit favorites…" to reorder,
  add and remove them in their own window, where folders that are gone are marked. It starts with Desktop and Downloads (added once to an older list; remove them and they stay gone);
  "Add separator" puts a line between groups; the arrow on "Add folder…" lists Windows' other folders (Documents, Pictures, OneDrive and so on) to add in one click.
  "Add folder…" takes a typed path, starting on the active panel's folder: a folder, a share or a server (`\\server`).
  One that can't be found is warned about, and Add again adds it anyway (a share may need a login first).
  "Edit…" (or a double-click) changes the picked favorite's path the same way. Both take a name to show it by
  ("Show it as"), used instead of the folder's own in the star menu, quick open and the list; empty keeps the folder's.
- Windows' own folders go by Explorer's names anywhere a path does: `shell:Downloads`, `shell:Desktop`, `shell:Documents`,
  `shell:Pictures`, `shell:Music`, `shell:Videos`, `shell:Profile`, `shell:OneDrive` and so on, wherever Windows has put them.
  A favorite saved that way follows the folder to another PC.
- Columns for name, size, type and modified. Click a header to sort. Names sort naturally (`report 2` before `report 10`).
- Right-click a header to turn columns on or off. Folders and search results each keep their own choice; results start without Type. Drag Name's edge to make it wider than the panel and the other columns move over.
- Press `*` in a panel and type to filter it; the filter and its match count show in the panel's status bar.
  Arrow keys still move through what's left, Backspace takes back a letter and Esc clears it.
  Wildcards work once the filter has started (`*` then `*.jpg` shows only jpgs), spaces separate terms, and `!` hides matches.
- Copy (F5) and move (F6) to the other panel, with a progress strip, Pause and Cancel. Every file job (delete, extract,
  archive, paste) runs in that strip and can be paused: it holds at the next file or piece of one until Resume.
  A file another program has open doesn't stop a job. A copy, move or delete carries on without asking and lists
  what didn't go at the end, each with a short reason and a checkbox; Retry tries the checked ones again, each to
  where it was going.
  Moves on the same drive are instant renames. They go straight there unless "Ask where to" is ticked in Settings.
- Copy as (Shift+F5) and move as (Shift+F6) ask for the full target path, so one item can get a new name on the way.
- When a name already exists: Replace, Skip, Keep both (`name (2).txt`) or Stop,
  optionally for the rest of the job. A default can be set in Settings.
- Rename (F2), new folder (F7), delete to the Recycle Bin (F8 / Delete), or permanently (Shift+Delete).
  With several picked, F2 opens a rename window with a live preview: wildcards (`report *` → `[##] Report *`),
  find and replace, or a regular expression, plus a number, the date, case changes and more. Right-click the new name
  (or use Insert) for every code and ready-made examples, like a number after the name. Untick items to leave
  them alone; names that would clash are shown in red and skipped. Swaps and shifts (1→2, 2→3) work.
  Network and removable drives have no Recycle Bin, so deleting there says it's for good and always asks.
- Copies show their speed and the time left once they've run a second.
- Drag and drop between panels and to or from Explorer. Ctrl copies, Shift moves; a plain drop asks: copy, move or create a shortcut here (named like Explorer's, "name - Shortcut.lnk").
  The **Create shortcut** command, which you can add to the toolbar or menu, makes one beside each picked item.
  On Windows, hold **Alt** as you start dragging one `.lnk` or `.url` onto the taskbar. SP offers a shortcut
  that opens the original through Explorer. Keep the original in place. Windows decides whether to accept the pin.
  **Create taskbar shortcut** in Ctrl+P makes a `- Taskbar.lnk` beside each selected item to drag normally.
  Select the resulting shortcut and use **Pin to Start** or **Pin to taskbar** in Ctrl+P.
  On recent Windows 11 builds, **Pin to taskbar** can also take the original item directly. SP registers
  a launcher under Start → All apps → Split Personality and automatically requests the Windows
  confirmation. Declining removes the newly created launcher. If Windows blocks the prompt,
  check the **Apps** sender under Settings → System → Notifications.
  When everything dropped on a folder is an archive, that menu can also extract it here or into its own folder.
  Copying one item into the folder it's already in asks what to call the copy.
- Symbolic links (to files or folders) and junctions are copied and moved as links, never as what they lead to.
  They keep their kind and their stored target exactly, broken ones and loops included; a relative link keeps its
  relative target, so from its new folder it may lead somewhere else. A link is one item: one already in the way
  asks like a file, and a real folder in the way is never replaced or written through (the link goes beside it
  as `name (2)`). Replacing one item is staged: the new link is made and checked beside it first, and the one it
  replaces is set aside and removed only once the new one is in. If that item fails, it is put back; if even that
  fails, the message says where it was left. A move to another drive removes the original only once the new link
  is in place. Junctions need no special rights; making a symbolic link needs Developer Mode or admin rights, and
  without them the job stops at that link with its destination unchanged. In any job that stops part way, the
  items already done stay done. A link's own dates and attributes aren't copied.
  Folders where another drive is mounted, and links of kinds other than these, aren't copied or moved.
  Deleting or renaming a link touches only the link.
- A folder reached through a junction above it is the same folder: copying it there makes `name (2)`, and moving it
  there leaves it as it is. Moving files onto another drive, including one mounted in a folder, copies each whole
  beside its destination before the original is deleted.
- Copying or moving somewhere that needs admin rights, like `C:\`, hands over to Windows' own copy engine,
  which asks for them the way Explorer does. Not when links are involved, or when the selection couldn't all be
  looked through first, since that engine may not keep links as links.
- Clipboard cut, copy and paste work with Explorer. Ctrl+C inside an archive takes the files out to a temporary folder first,
  so they paste anywhere. Ctrl+Shift+C copies paths as text.
  Files copied over Remote Desktop (or out of Outlook) arrive as contents rather than paths: pasting them into a
  folder reads them straight off the clipboard, with SP's own progress, conflict questions, Pause and Cancel.
- Panels refresh by themselves when files change on disk.
- Only a row's name picks it, as in Directory Opus. Clicking beside the name (in Size, Type, Modified or past
  them) clears the selection and outlines that file, and right-clicking there gives the folder's menu, the same
  as blank space, so even a full list has room for it. Only the name is highlighted when picked.
  Settings > Panels > Select the whole row turns this off.
- Rest the mouse on a file for half a second and Windows' thumbnail of it shows beside the pointer: pictures, videos,
  PDFs, anything with a thumbnail. Settings > Panels turns it off.
- Open (Enter) with the Windows default program, **Open with…** to pick one, or **Run as administrator** for programs,
  scripts, installers and shortcuts. PowerShell scripts get **Run with PowerShell**: PowerShell 7 if installed, in the
  script's folder, with the window left open afterwards (Shift runs it as administrator). F4 opens in Notepad (or your own command on F4).
- **Properties** (Alt+Enter) is SP's own window: location, size (folders are counted while it's open), created,
  modified and accessed dates you can type over or set to Now, and the Read-only, Hidden, System and Archive
  attributes. With several items picked, dates that differ show blank and only the boxes you change are applied.
  A shortcut also shows its target, arguments, start-in folder, window, comment, icon (Change… picks another) and
  Run as administrator, all editable. A program shows its version details and Explorer's "always run this program
  as an administrator" setting for you. **Windows properties…** at its bottom (or the Windows properties command)
  opens Windows' own.
- **More Windows options** (or Shift+right-click) shows Windows' own right-click menu, with whatever other programs
  add to it.
- **Undo** (Ctrl+Z) takes back the last change: copies, moves, renames, new files and folders, deletes to the
  Recycle Bin, Touch and changed dates. It remembers the last 20. Copies are only taken back to the Recycle Bin, and only if
  nothing in them changed since. Permanent deletes, replaced files, and batch renames that chain or swap names
  (a→b, b→c) can't be undone.
- Other commands: **New file** (Shift+F4), **Move into a new folder…**, **Copy name** and **Touch** (sets the
  modified time to now).
- The right-click menu starts short: a line of Copy ▾ / Move ▾ / Rename / Delete ▾ buttons (copy and move go to the other
  panel), Open ▾ (Open with, Run with PowerShell, Run as administrator, new tab or window, other panel), Extract ▾ for archives, add to
  archive, New folder ▾ and Pin tab, a line of Copy / Copy path ▾ / Cut / Paste for the clipboard, and Properties ▾.
  Everything else (open, extract, delete, terminal, favorites and so on) can be added from "Customize this menu…"
  at its bottom, which opens its own window. Items only show when they fit what's picked.
  Any items, your commands included, can share a line of buttons: Ctrl-click up to five there
  and press Group as buttons.
- **Dropdown buttons** save room on the toolbar and in the menu: one button does the usual thing, and the arrow
  beside it offers the rest. The standard menu has Open ▾ and Properties ▾, with the rest as lines of buttons
  (Mount, Unmount, Archive, Extract; New folder, file, archive; Copy as, Move as, Rename, Delete; and so on). Customize doesn't offer ready-made ones, so you combine your own; every command stays in
  Available until it's used on its own, so one can be in a dropdown and on its own too. The box above
  Available filters it by name. Make your own by Ctrl-clicking a few and pressing Combine as dropdown: the first is
  what the button does, and Edit… reorders them. Ungroup takes one apart. In the menu, only the choices that fit
  what's picked are offered, and the first of those is the button. The menu only shows what can be used right now: items and buttons that don't fit what's picked are left out.
  Menu items show their icons (the toolbar's, in the theme's Icons color), and so does the Customize window.
  Each line of buttons shows icons and labels, or just one of them: pick it and Edit group… in Customize, which also
  reorders its buttons or takes some out.
- Calculate sizes works out folder sizes and shows them in the Size column. The tab keeps them, and the sizes of
  every folder underneath, until it closes, so stepping into a subfolder shows its folders' sizes straight away.
  Copying, moving or deleting there forgets the ones that changed; Ctrl+R forgets them for this folder.
  Ctrl+Shift+S, or right-clicking a folder, does the picked folders (just the one under the cursor if that's all);
  right-clicking blank space or the toolbar button does every folder. With only files picked it does them all.
  The menu item says what it will do. While it runs, the folder being measured
  shows a spinner and a running total, the status bar shows progress, and Esc stops it.
- Ctrl+P lists every command by name, your own included. Type a few letters and press Enter.
  The palette, the toolbar and the right-click menu all draw on the same list, so any command can go in any of them.

### Your own commands

Settings > Commands holds programs you run from a toolbar button, the right-click menu or Ctrl+P,
such as Git Bash or Claude Code in the current folder. A new command waits in Available in the toolbar
and menu windows until added there. Right-click its button or menu item to edit it. Each has a name, an optional button label
(otherwise the button shows its icon), a description for the tooltip, a shortcut, an icon and a command line.

A shortcut is a function key, or anything with Ctrl or Alt. One a built-in command has, the command takes over:
put your editor on F4 to edit with it. The icon is the program's own unless you choose one: any icon inside
an exe or dll, or an `.ico` or picture from anywhere, which is copied in with the settings so an export carries it.
Right-click the command box to put in a code; they're filled in when it runs.
Directory Opus's `{sourcepath}`, `{destpath}` and `{filepath}` work too, so its commands paste straight in:

| Code | Becomes |
| --- | --- |
| `{folder}` / `{foldername}` | This panel's folder, as a path / just its name |
| `{file}` / `{name}` | The item under the cursor, as a path / just its name |
| `{row}` / `{column}` | Line and column of the current text match, counting from 1. Both default to 1 outside text results. `{line}` also works for `{row}`. |
| `{basename}` / `{ext}` | Its name without the extension / the extension without the dot |
| `{files}` / `{names}` | Everything picked, as paths / just names |
| `{eachfile}` | Runs the command once per picked item, one after another, with that item's path. `{name}`, `{basename}`, `{ext}` and `{file}` follow the same item, so `docker cp {eachfile} box:/app/{name}` copies each one |
| `{other}` / `{otherfile}` | The other panel's folder / the item under its cursor (for diff tools) |

Paths with spaces get quotes, unless the code is already in quotes. `%VARIABLES%` are expanded.
Run from a right-click on blank space, or from a tab's right-click menu (which lists your commands),
`{file}`, `{files}`, `{name}` and the rest stand for that folder itself, so `code {file}` opens the folder.
Tick **Run as administrator** on a command to always elevate it, or hold **Shift** when clicking any
command's button or menu item to elevate it that once; Windows asks first.
Commands start in the panel's folder. A command that needs a code with nothing to stand for
(a folder on a device, say) says so instead of running.

```
"C:\Program Files\Git\git-bash.exe" --cd={sourcepath}
"%LOCALAPPDATA%\Microsoft\WindowsApps\wt.exe" new-tab --startingDirectory {sourcepath}
"C:\Program Files\WinMerge\WinMergeU.exe" {file} {otherfile}
code --goto {file}:{row}:{column}
"C:\Program Files\Notepad++\notepad++.exe" -n{row} -c{column} {file}
```

### Archives

- Press Enter on a zip, 7z, rar, tar, tar.gz, tar.bz2, tar.xz or iso to browse it like a folder.
- An ISO image can also be mounted as a drive (Extract ▾ > Mount, which opens the drive) and unmounted from the image or
  from its drive in the drive list (Extract ▾ > Unmount). No admin rights needed; Explorer doesn't open.
- Copy files out of an archive with F5, move them out with F6, or extract whole archives with Alt+F9
  or Extract here. Each goes into a folder named after it; a name already taken gets a free one.
- Zip, tar and tar.gz archives can be changed: F5/F6, drag and drop or paste into an archive panel adds files,
  Delete removes them, and F7 makes a folder inside. New files in a password-protected zip get its password.
- An archive inside an archive opens like a folder too (`outer.zip\inner.zip`), from a temporary copy.
  It can be read and copied out of, but not changed; extract it first to change it.
- Open a file inside an archive and it is extracted to a temporary folder,
  which is cleaned up when the app closes.
- Password-protected archives (zip ZipCrypto and AES, 7z, rar) don't open at all until the password is given,
  and say plainly when it is wrong. The password lasts while the archive is open in a panel, or for the
  whole session if you allow it, and is never written to disk.
- Alt+F5 creates a zip, tar or tar.gz from the selection. Zips can have a password
  with AES-256 (7-Zip, WinRAR, WinZip) or ZipCrypto (opens in Windows Explorer, weak).
- "New archive…" makes an empty zip, tar or tar.gz to drop or paste files into later. It can be added to the
  right-click menu or the toolbar, and is in Ctrl+P. An empty archive can't have a password, since files added
  later take the archive's; for a protected one, pick the files first and use Alt+F5.

7z, rar, tar.bz2, tar.xz and iso can be opened but not changed or created: nothing free and managed writes the first four,
and an ISO image can't be changed in place (Windows mounts them read-only too).
Files in an archive can't be renamed yet. Adding to an AES-encrypted zip rewrites the whole archive,
because the zip library can't add AES files in place.
Archives can't hold links yet: adding or archiving a selection with a symbolic link or junction anywhere in it
stops before the archive is changed or anything is deleted. Links stored in an archive made elsewhere aren't
made as links when extracting. Extracting never writes through a link or mounted drive below the folder chosen to
extract to (that folder itself may be one): one in the way of anything selected, even a folder the archive only
implies, stops the extraction before anything is written through it. A link in place of a file is replaced as a
file, leaving what it leads to alone; a folder or link to one where a file would go stops the extraction.
An archive reached through a link can be read but not changed; open the archive itself.

### Search

Ctrl+F searches the folder you're in and its subfolders. Look for names (like the filter: `*.pdf report`,
`!thumb*` leaves those out), text inside files (match case, whole word or a regular expression), a size range
in MB, or when it was modified (today, the last 7 or 30 days, the last year, or between two dates).

The search runs in the dialog, and the results open in a new tab once something turns up; if nothing does, the
dialog says so and keeps what you typed, to fix and try again. Results show the folder each one is in, its size and date.
Select a text result to preview the first match with enough context to fill the pane. If the file has
several matches, use **↑** and **↓** beside the match count to step through them, including matches
on the same line. Matching lines are tinted and the current match is bold and underlined. **+20 lines** adds
more context, **Show entire file** lets you scroll through the file, and **Back to match** restores the
compact view. Extra lines are loaded only for the selected file. In **Settings > Search**,
put the preview below the results, on the right, or choose **Auto** (the default). Auto moves it to the right when
the panel is at least 1,000 logical pixels wide. Assign one of the editor commands above to F4 to jump to the match.

Results come in as they're found; Esc stops a search, and Ctrl+R runs it again. Enter or a double-click
on a result opens it as it would in its folder, except that a folder or archive opens in a new tab, so the results
stay where they are. The right-click menu always starts with Show in its folder, which opens the folder it's in
in a new tab with it picked. Copy and move to the other panel, delete and the clipboard work on results as in a folder.
Ctrl+F in a results tab starts from that search, and in any other tab from what you last searched for there.
Names and text you searched for are in the boxes' dropdowns.

With **Open the folders from last time** enabled, closing the app saves each tab's search criteria and
the open result lists. `settings.searches.json` beside the settings file holds paths, file metadata and
match positions. Previews are read from disk when selected. Restored lists can be stale or partial;
press Ctrl+R to run the search again. Close a results tab before quitting to leave it out of the saved list.

When [Everything](https://www.voidtools.com/) is running, it lists what to look at, so name searches are instant
and a text search only has to read the files that fit, several at a time. Without it the folders are walked one
by one, which on a whole drive takes a while. Binary files are skipped, and so are files over 50 MB.
Settings > Search changes that limit, turns Everything off, and lists folders to leave out: by default
`$Recycle.Bin`, `System Volume Information`, `WinSxS`, `AppData\Local\Temp`, `node_modules` and `.git`,
unless the search starts inside one. The search window says which it's skipping; **Change** there edits the
list for that search only, or **Skip nothing** searches them all.

### Quick open

Ctrl+Shift+O opens a small search box for folders. It lists favorites, recent
folders and drives, and completes typed paths (`~`, `%APPDATA%`, `shell:Downloads`, `\\server\share`).
If [Everything](https://www.voidtools.com/) is running, it searches every folder on
your drives as you type. Enter opens in the active panel; Ctrl+Enter opens in the other one.
With nothing typed, the folder you were in before this one is picked, so Ctrl+Shift+O, Enter flips between two.
A drive letter on its own (`C:`) means that drive.
Settings can include files too, change the result limit and exclude folders.

### Single pane and more windows

- F9 (or Settings > General > Show a single panel) shows one panel instead of two. The other closes all its tabs,
  pinned ones too, and waits on the drive list holding nothing open; F9 again brings it back on the same folder as the
  one you were using. Tab and Shift+Tab step forward and back through the shown panel's tabs, as Ctrl+Tab and Ctrl+Shift+Tab do. It stays the way you left it.
- With one panel, F5/F6 ask where to (as Copy as and Move as do), and menu items and toolbar buttons aimed at the
  other panel (Swap, Same folder, Open there, Extract there) stay out of the way. Drag files between windows instead.
- Ctrl+N opens another window in single pane on this folder; "Open in new window" on a folder's or a tab's
  right-click menu does the same for that folder. Ctrl+N works even when only one copy is allowed. Only the first
  window saves its tabs, layout and size, so a second one closing doesn't overwrite them, and folders sent from
  Explorer or the taskbar go to the first window.
- **Settings → General → New windows** defaults to **Cascade**. New windows use the current size and
  step down and right, wrapping at the screen edges. **Match current window** uses the same position
  and size. Both keep maximized windows maximized. **Last saved layout** uses the saved size and
  position with the original 40-pixel offset.
- Right-click SP's taskbar button for its recent folders (each opens in a new tab), New window and Quick open.

### Keys

| Key | Does |
| --- | --- |
| Ctrl+Shift+O | Quick open |
| Ctrl+P | Find and run any command |
| Tab | Switch panel (in single pane: next tab; Shift+Tab goes back) |
| Enter / Backspace | Open / go up |
| Alt+Left / Alt+Right / Alt+Up | Back / forward / up |
| Mouse back / forward buttons | Back / forward in the panel under the mouse |
| \\ | Root of the drive |
| F2 | Rename |
| F3 / F4 | Open with Windows / edit |
| F5 / F6 | Copy / move to the other panel |
| Shift+F5 / Shift+F6 | Copy as / move as |
| F7 or Ctrl+Shift+N | New folder |
| F8 or Delete | Recycle; Shift+Delete deletes permanently |
| Alt+F5 / Alt+F9 | Create archive / extract |
| * | Filter (Esc clears) |
| Ctrl+F | Search for files |
| Ctrl+G / Ctrl+Shift+G | Next / previous match in the selected search result |
| Ctrl+M / Ctrl+E | Show 20 more lines / toggle the entire file in the search preview |
| Ctrl+L or Alt+D | Edit the path (Alt+Down for recent folders) |
| Ctrl+D | Favorite this folder |
| Ctrl+R | Refresh |
| Ctrl+Shift+S | Calculate folder sizes |
| Ctrl+A, Insert | Select all, toggle selection and move down |
| Ctrl+C / Ctrl+X / Ctrl+V | Clipboard |
| Ctrl+Shift+C | Copy paths |
| Ctrl+U | Swap panels (and their tabs) |
| Ctrl+T / Ctrl+W or Ctrl+F4 | New tab / close tab |
| Ctrl+Shift+P | Pin or unpin the tab |
| Ctrl+Enter | Open picked folders in new tabs |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+= | Show this folder in the other panel |
| F9 | Single pane: one panel or both |
| Ctrl+N | New window, in single pane |
| Alt+Enter | Properties |
| Shift+F4 | New file |
| Ctrl+Z | Undo |
| Ctrl+, | Settings |

Typing letters in a list jumps to the first matching name.

## Settings

Ctrl+, or the gear in the bottom bar. Apply saves without closing.

- **General**: open last time's folders or fixed ones, allow more than one copy, a single panel, always run as administrator
  (which stops Windows letting you drag files in from Explorer), open folders instead of File Explorer, update checks.
- **Panels**: hidden and system files, folders first, exact sizes,
  clearing the filter on folder change, auto-refresh, where tabs go, when to ask before opening many tabs, and buttons for the toolbar and menu windows.
- **Commands**: your own commands. An editor or terminal from an older version's Programs tab became one.
- **Copying**: confirm copy/move and delete, Recycle Bin, what to do when a name exists.
- **Archives**: open archives as folders, default format, compression and encryption,
  remembering passwords for the session.
- **Quick open**: Everything on or off, include files, result limit, excluded folders.
- **Search**: Everything for name searches, the largest file to read for text, excluded folders.
  It shows which Everything SP is using and its version (1.4 or newer is needed), with a link to voidtools.com
  when none is running. "Use" picks a copy: whichever is running (the 1.5 alpha first), or one in particular,
  such as the main instance or one started with `-instance`. Quick open uses the same one.

Preferences live under `%LOCALAPPDATA%\SplitPersonality`, per computer.

### Moving settings to another PC

**Export…** at the bottom of Settings (or "Export settings…" in Ctrl+P) saves one `.json` file with
everything in Settings, the toolbar and menu layout and the theme choice. Ticked by default, and optional:
your commands, the color themes, favorites and fixed start folders. Window placement, open folders and tabs,
history and the last update check stay on each PC.

**Import…** replaces the settings with the file's. Anything the file left out is kept as it was,
and the old `themes.json` is backed up beside it. Opening folders instead of File Explorer is never imported:
it changes Windows, so turn it on per PC.

### Instead of File Explorer

With "Open folders in Split Personality instead of File Explorer" on, folders and drives opened from
the desktop and other programs open in a new tab in the panel in use (or switch to a tab already showing them), and start Split Personality
if it isn't running. This PC and Home show the drives list. Archives Explorer would open as folders
(.zip, and .7z, .tar, .gz… on Windows 11) open in Split Personality too, from a browser's download list say,
unless "Open archives as folders" is off; then they go back to Explorer.

It sets this user's default folder action (under `HKCU\Software\Classes`, no admin rights) to
`SplitPersonalityOpen.exe`, a small native helper beside the app. It passes real folders to
Split Personality and everything else (Control Panel, the Recycle Bin, folders that aren't there) back to
File Explorer, as it does if Split Personality is gone or doesn't answer. Turning it off puts back whatever
was the default before.

Win+E launches Split Personality just like its shortcut, using your usual startup and multiple-copy settings.
Newer Windows 11 builds can bypass the folder action for Win+E. With this setting on,
`SplitPersonalityOpen.exe --win-e` starts at sign-in and stays running after the window closes.
It handles plain Win+E only. Turning the setting off stops the helper and removes its startup entry.

Not covered: "Show in folder" from browsers and other apps, which asks Explorer directly, and the
open/save dialogs, which are Windows' own. If the app's folder moves, the next start points Windows at the
new helper. Turn it off before deleting Split Personality, or folders will open through a helper that's gone.
With "Always run as administrator" on, opening a folder while Split Personality is closed brings up Windows'
admin prompt, as starting it does. The running copy accepts only folders from the helper.
Debug builds get a plain .NET build of the helper beside them, so this works from VS Code too. Turning it on
there points Windows at that build until it's turned on from another copy.

## Themes

The lines button beside it sets the density: Compact, Comfortable or Spacious, which is how much room
rows, lists, buttons and dialogs get. It changes straight away.

The palette button in the bottom bar switches themes. **Edit themes…** opens the same
editor as Brain Pending. Themes are stored in `%LOCALAPPDATA%\SplitPersonality\themes.json`
in the same format, so a palette can be copied between the two apps.
The bundled defaults are in `src/SplitPersonality/DefaultThemes.json`.

**Search preview** in the theme editor sets the colors for keywords, strings, numbers and comments.
The preview highlights common source files, scripts, SQL, JSON and markup one line at a time.
It keeps the search match bold and underlined. Plain text and logs use the normal text color.

Each theme also has a corner radius (Shape, at the bottom of the editor), used by everything:
buttons, boxes, lists and menus. 0 is square, and is what the bundled themes use; up to 20 rounds them.
Brain Pending ignores the radius, so themes still copy between the two apps.

Themes draw files and folders as line icons in the theme's icon color: outlines for folders, drives,
programs, shortcuts, archives, images, audio, video, code and text, and a plain page for the rest.
Untick **Line icons** under Shape for Windows' own icons in that theme. **File icons** colors them; Auto uses
the theme's Icons color. Brain Pending ignores both.
Your own commands keep their program's icon, tinted in the Icons color on the toolbar and in menus: the shape stays,
the colours go (the light parts carry the color on a dark theme, the dark parts on a light one).

## Updates and releases

On start (or every N days, set in Settings) the app checks GitHub for the latest release of
`runamonk/SplitPersonality`. If there is a newer one, the update button offers to install it:
the download is checked against `SHA256SUMS`, the current files are kept in a `backup` folder,
and a small updater swaps the files and restarts the app.

Pushing a tag such as `v1.2.3` builds the release zip and checksums in GitHub Actions.
Tags with a `-` (`v1.2.3-beta`) become pre-releases, which the update check ignores.

## Portable Windows build

```powershell
dotnet publish src/SplitPersonality -c Release -r win-x64 --self-contained true -o artifacts/SplitPersonality
```

Copy the whole output folder anywhere and run `SplitPersonality.exe`. No .NET install needed.
`publish.cmd` does the same into the local tools folder, plus the folder opener, which is Native AOT and so
needs the C++ build tools from Visual Studio:

```powershell
dotnet publish src/SplitPersonality.Opener -c Release -o artifacts/opener
```

## Tests

```powershell
dotnet test SplitPersonality.slnx
```

Tests cover copy, move, conflicts, delete and rename, every archive format with and without
passwords, Quick open ranking, the updater, and the main window driven headlessly.
Everything tests are skipped when Everything isn't running. Set `SPLIT_SCREENSHOTS` to a
folder to render screenshots of the window and dialogs in each theme.

## App icon

One window, two panels, two moods. Regenerate the PNG and multi-size ICO with:

```powershell
pwsh -File scripts/Generate-AppIcon.ps1
```

## Source layout

- `src/SplitPersonality`: Avalonia application and UI.
- `src/SplitPersonality.Core`: file operations, archives, locations, filters and the update installer.
- `src/SplitPersonality.Updater`: the small updater that replaces the app's files.
- `src/SplitPersonality.Opener`: `SplitPersonalityOpen.exe`, which Windows runs to open folders when it stands in for File Explorer.
- `tests/SplitPersonality.Tests`: core, archive, updater and window tests.

See `THIRD-PARTY-NOTICES.md`.
