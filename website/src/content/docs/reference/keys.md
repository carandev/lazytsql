---
title: Keys
description: Every key of the TUI, by panel and dialog. The same list lazytsql shows with ? and in its footer.
---

This list mirrors the registry lazytsql uses for its footer and help dialog, so it is exactly what the app shows
with `?` (or `F1`).

## Global

| Key | Action |
| --- | --- |
| `1`-`6` / `Alt+1`-`Alt+6` | Focus a panel (`Alt+` also works inside the editor) |
| `Tab` | Next panel |
| `h` `j` `k` `l` | Move (outside the editor) |
| `g` / `G` | Top / bottom |
| `Ctrl+D` / `Ctrl+U` | Page down / up |
| `Alt+↓` / `Alt+↑` | Make the focused panel taller / shorter (`+` / `-` outside the editor) |
| `Alt+→` / `Alt+←` | Widen / narrow the left column |
| `F5` / `Ctrl+E` | Run the selection, or the whole script batch by batch |
| `Ctrl+K` | Cancel the running query, export or import, and everything queued after it |
| `Ctrl+O` / `Ctrl+S` | Open / save a `.sql` file |
| `Ctrl+T` / `Ctrl+W` | New query tab / close the current one (asks first if it has unsaved changes) |
| `Alt+PageDown` / `Alt+PageUp` | Next / previous query tab |
| `F2` | Vim mode on / off in the query editor ([vim mode](/lazytsql/guides/vim-mode/)) |
| `Ctrl+H` / `J` / `K` / `L` | In vim mode, move to the panel on the left / below / above / on the right; `Ctrl+C` cancels |
| `?` / `F1` | Help for the focused panel (`F1` inside the editor) |
| `q` / `Esc` / `Ctrl+Q` | Quit after confirming (`q` and `Esc` only outside the editor) |

## Panels

| Panel | Key | Action |
| --- | --- | --- |
| Connections `[1]` | `Enter` | Connect |
| | `a` / `e` / `d` | Add / edit / delete a connection |
| Files `[2]` | `Enter` | Open the script, or expand/collapse a folder |
| | `h` / `l` | Collapse / expand |
| | `o` | Add a folder (remembered across sessions) |
| | `d` | Remove the selected top-level folder from the panel |
| | `/` | Search folders and scripts at any depth |
| | `n` / `N` | Next / previous match |
| | `r` | Refresh |
| File search | *text* | Search as you type; the first match is selected |
| | `Enter` / `Esc` | Keep the match / go back to where you were |
| | `Backspace` | Delete a character (on an empty search, cancel) |
| Schema `[3]` | `Enter`, `l` / `h` | Expand / collapse |
| | `s` | `SELECT TOP (100)` from the selected table or view in SQL Server, `SELECT ... LIMIT 100` in PostgreSQL |
| | `e` | Open the selected procedure or function definition |
| | `r` | Reload the schema and the completion names |
| | `x` / `i` | Export the selected database to `.bacpac` / import a `.bacpac` (SQL Server connections only) |
| Query `[4]` | `F5` | Run the selection or everything |
| | `Ctrl+K` | Cancel |
| | `Ctrl+S` | Save |
| | `Ctrl+V` | Paste the system clipboard |
| | `Tab` / `Ctrl+Space` | Accept / open completion (`Esc` closes it) |
| | `↑` / `↓` | Pick a suggestion |
| | `Esc` | Leave the editor (in vim mode, back to normal mode) |
| Results `[5]` | `e` / `Enter` | Edit the selected cell |
| | `s` | Save the edits (shows the script first) |
| | `u` / `U` | Undo the selected cell / every edit |
| | `[` / `]` | Previous / next result set |
| | `y` | Copy the selected cell, or the cells selected with `Shift`+arrows (`Ctrl+A` for all) |
| | `x` | Export to CSV or Excel (name the file `.xlsx`), or copy it as CSV (`Alt+C` in the dialog) |
| | `m` | Row limit |
| | `h` `j` `k` `l` | Move between cells |
| Messages `[6]` | `j` / `k` | Scroll |

## Dialogs

| Dialog | Key | Action |
| --- | --- | --- |
| File picker | `Tab` | Complete the path |
| | `↓` | Move into the list |
| | `Enter` / `l` | Open a folder or pick a file |
| | `h` / `Backspace` | Go up a folder |
| | `Esc` | Cancel |
| Confirmation | `y` / `n` | Press the button marked `(y)` / `(n)` |
| | `←` `→` (or `h` `l`) | Choose a button; the chosen one is highlighted |
| | `Enter` | Press the chosen button |
| | `Esc` | Cancel |
| Connection form | `Tab` | Next field |
| | `←` `→` | Choose an option |
| | `Enter` / `Esc` | Save / cancel |
| Edit cell | `Enter` | Set the typed value |
| | `Ctrl+N` | Set `NULL` |
| | `Esc` | Cancel |
| Row limit | `Enter` / `Esc` | Apply / cancel |
| Database name | `Enter` / `Esc` | Import / cancel |
| Help | `a` | Switch between this panel's keys and every key |
| | `j` / `k` | Scroll |
| | `Esc` | Close |
