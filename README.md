# lazytsql

A lazygit-style terminal client for SQL Server and PostgreSQL: browse the schema, write SQL with completion from your
database, run it, page through results and export them, all from the keyboard. It also has a headless mode with JSON
output for scripts and coding agents. It ships as a single native binary you can copy to the server that hosts the
database.

**Documentation: <https://carandev.github.io/lazytsql/> · [en español](https://carandev.github.io/lazytsql/es/)**

- [Requirements](#requirements)
- [Install](#install)
- [Quick start](#quick-start)
- [Using the TUI](#using-the-tui)
- [Headless mode (scripts and agents)](#headless-mode-scripts-and-agents)
- [Backups with .bacpac](#backups-with-bacpac)
- [Configuration reference](#configuration-reference)
- [Troubleshooting](#troubleshooting)
- [Development](#development)
- [License](#license)

## Requirements

| What | Needed for | Notes |
| --- | --- | --- |
| A SQL Server or a PostgreSQL you can reach | Everything | SQL Server 2016 or later or Azure SQL (tested against SQL Server 2022), or PostgreSQL. |
| ICU (`libicu`) and OpenSSL | Linux only | Present on virtually every distribution. Windows and macOS need nothing. |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | Installing with `dotnet tool`, or building | Not needed to run the native binary. |
| [sqlpackage](https://learn.microsoft.com/sql/tools/sqlpackage/sqlpackage) | Only `.bacpac` export and import, which is SQL Server only | `dotnet tool install -g microsoft.sqlpackage` |

## Install

Pick one option.

### Option 1: .NET tool (any OS with the .NET 10 SDK)

```bash
dotnet tool install -g lazytsql
lazytsql --version
```

The tool is the native binary of your platform (linux-x64, linux-arm64, win-x64, osx-arm64); other platforms get a
build that runs on the .NET 10 runtime. If `lazytsql` is not found, add `~/.dotnet/tools` (Windows:
`%USERPROFILE%\.dotnet\tools`) to your `PATH`. Update with `dotnet tool update -g lazytsql`.

When a newer release exists, the TUI says so in the messages panel, with the update command for a dotnet tool or the
release page for a downloaded binary. It asks NuGet.org at most once a day, shows nothing when offline, and
`LAZYTSQL_NO_UPDATE_CHECK=1` turns it off.

### Option 2: install script (no .NET needed)

One command downloads the native binary of the latest release, checks its SHA-256 and puts it on your `PATH`.

Linux and macOS (installs to `~/.local/bin`):

```bash
curl -fsSL https://raw.githubusercontent.com/carandev/lazytsql/main/install.sh | sh
```

Windows, in PowerShell (installs to `%LOCALAPPDATA%\lazytsql\bin` and adds it to your user `PATH`):

```powershell
irm https://raw.githubusercontent.com/carandev/lazytsql/main/install.ps1 | iex
```

Run the same command again to update. `LAZYTSQL_INSTALL_DIR` changes where it installs and `LAZYTSQL_VERSION=0.1.3`
installs a given version. Builds exist for linux-x64, linux-arm64, osx-arm64 (Apple Silicon) and win-x64; on an
Intel Mac use the .NET tool.

To do it by hand instead, download `lazytsql-<platform>.tar.gz` (`.zip` on Windows) from the releases page, check it
against `SHA256SUMS`, extract it and put `lazytsql` on your `PATH`.

Every release is listed at <https://github.com/carandev/lazytsql/releases>.

### Option 3: build from source

```bash
git clone https://github.com/carandev/lazytsql.git
cd lazytsql
dotnet publish src/LazyTsql -c Release -r linux-x64 -o dist   # or linux-arm64, win-x64, osx-arm64
./dist/lazytsql --version
```

The result is a single file of about 21 MB. Native AOT only compiles for the OS you build on.

## Quick start

1. Save a connection. Keep the password in an environment variable so it never lands in the file:

   ```bash
   export DEV_DB_PASSWORD='your-password'
   lazytsql connections add dev 'Server=localhost,1433;Database=app;User Id=sa;Password=${DEV_DB_PASSWORD};TrustServerCertificate=true'
   ```

   You can also add it from the TUI: run `lazytsql`, press `a` in the connections panel and fill in the form.

   PostgreSQL works the same way. Pick *PostgreSQL* in the dialog's *Provider* selector, or save a `postgres://` URI
   from the command line, because the URI already says which engine it is:

   ```bash
   lazytsql connections add pg 'postgres://app:${PG_PASSWORD}@localhost:5432/app'
   ```

2. Open the TUI connected to it:

   ```bash
   lazytsql -c dev
   ```

3. Write a query in the editor (panel `4`) and press `F5`. The results appear in panel `5` and the server
   messages in panel `6`.

4. Press `?` at any time to see the keys of the panel you are in. `q` quits.

## Using the TUI

```bash
lazytsql                        # pick or create a connection in panel [1]
lazytsql -c dev                 # connect on start
lazytsql -c dev migration.sql   # edit a script (created on the first save if it does not exist)
lazytsql -c dev ./scripts       # browse a folder of scripts in panel [2]
```

The screen has six panels: connections `[1]`, files `[2]`, schema `[3]`, query `[4]`, results `[5]` and messages `[6]`.
The footer always shows the keys of the focused panel or dialog.

The files panel shows the folders you add with `o` (or give on the command line) and remembers them across sessions,
in `~/.config/lazytsql/folders.json`; `d` removes one from the panel, not from disk. A script given on the command
line shows its folder for that session only. Each tree lists subfolders and `.sql` files, without hidden folders such
as `.git`.

### Keys

| Key | Where | Action |
| --- | --- | --- |
| `1`-`6`, `Alt+1`-`Alt+6`, `Tab` | Anywhere | Focus a panel (`Alt+` also works inside the editor) |
| `F5` / `Ctrl+E` | Anywhere | Run the selection, or the whole script batch by batch (`GO`, `GO n`) |
| `Ctrl+K` | Anywhere | Cancel the running query, export or import, and everything queued after it |
| `Ctrl+O` / `Ctrl+S` | Anywhere | Open / save a `.sql` file; the title shows `*` while there are unsaved changes |
| `Alt+S` / `Ctrl+Shift+S` | Anywhere | Save the selection, the script last run or the whole query to a `.sql` file you choose, without retargeting the tab (`Ctrl+Shift+S` only where the terminal tells it apart from `Ctrl+S`) |
| `Alt+C` | Anywhere | Reconnect the current tab to another saved connection; with several databases, asks which to use, starting on the first that is not a system one |
| `Alt+D` | Anywhere | Switch the current connection to another database (tabs on the same connection follow) |
| `Ctrl+T` / `Ctrl+W` | Anywhere | New query tab / close the current one (asks first if it has unsaved changes; the last tab leaves an empty editor) |
| `Alt+PageDown` / `Alt+PageUp` | Anywhere | Next / previous query tab; the query title shows its position (`2/3`) |
| `?` / `F1` | Anywhere | Keys of the focused panel; `a` in the help switches to every key |
| `F2` | Anywhere | Vim mode on / off for the query editor (normal, insert and visual modes, `:` commands); kept for the next session |
| `Ctrl+H` / `Ctrl+J` / `Ctrl+K` / `Ctrl+L` | Anywhere, vim mode | Move to the panel on the left / below / above / on the right; `Ctrl+C` then cancels instead of `Ctrl+K` |
| `q` / `Esc` / `Ctrl+Q` | Anywhere | Quit after confirming (`q` and `Esc` only outside the editor, where `Esc` leaves it) |
| `h` `j` `k` `l`, `g` / `G`, `Ctrl+D` / `Ctrl+U` | Outside the editor | Vim motions |
| `Alt+↓` / `Alt+↑` (or `+` / `-` outside the editor) | Anywhere | Make the focused panel taller / shorter; schema and results grow by shrinking files and the query |
| `Alt+→` / `Alt+←` | Anywhere | Widen / narrow the left column. Sizes are kept for the next session |
| `Enter` | Connections | Connect |
| `a` / `e` / `d` | Connections | Add, edit or delete a connection |
| `Enter` | Files | Open the selected script in the editor (asks first if there are unsaved changes), or expand a folder |
| `h` / `l` | Files | Collapse / expand a folder |
| `o` / `d` | Files | Add a folder, remembered across sessions / remove the selected top-level folder from the panel |
| `/`, then `n` / `N` | Files | Search folders and scripts at any depth, like vim: type to jump, `Enter` keeps the match, `Esc` goes back; `n`/`N` move to the next/previous match |
| `r` | Files | Refresh after files change on disk; saving a new script refreshes it too |
| `Enter`, `h` / `l` | Schema | Expand or collapse |
| `s` | Schema | `SELECT TOP (100)` (SQL Server) or `LIMIT 100` (PostgreSQL) from the selected table or view |
| `e` | Schema | Open the selected procedure or function definition in the editor |
| `r` | Schema | Reload the schema and the completion names |
| `x` / `i` | Schema | Export the selected database to a `.bacpac` / import a `.bacpac` as a new database (SQL Server only) |
| `Ctrl+C` / `Ctrl+X` | Query, text fields | Copy / cut the selection (the current line when nothing is selected) to the system clipboard |
| `Ctrl+V` | Query, text fields | Paste the system clipboard (the terminal's own paste, usually `Ctrl+Shift+V`, works too) |
| `Tab` / `Ctrl+Space` | Query | Accept / open the completion list (`Esc` closes it); `↑` / `↓` pick a suggestion |
| `Esc` | Query | Leave the editor (in vim mode, back to normal mode; `Ctrl+H`/`J`/`K`/`L` or `Alt+1`-`Alt+6` leave it) |
| `e` / `Enter` | Results | Edit the selected cell; `Ctrl+N` in the dialog sets `NULL` |
| `s` | Results | Save the edits: shows the script that runs, then runs it once confirmed |
| `u` / `U` | Results | Undo the edit of the selected cell / every edit |
| `[` / `]` | Results | Previous / next result set |
| `y` | Results | Copy the selected cell; select several with `Shift`+arrows (`Ctrl+A` for all) to copy them as tab-separated rows |
| `x` | Results | Export the current result set to CSV or Excel (`.xlsx`) with every row, or copy it as CSV (`Alt+C` in the dialog) |
| `m` | Results | Row limit: how many rows each result set fetches, or `all` |
| `f` | Results | Follow the selected cell's foreign key: opens and runs, in a new tab, a `SELECT` of the row it references (asks which key when the column is in several) |

### Connections

Panel `[1]` lists the saved profiles. Every profile belongs to an engine, chosen in the dialog's *Provider* selector
(*SQL Server* or *PostgreSQL*); a profile saved before this option existed is SQL Server, so an existing
`connections.json` keeps working.

The add/edit dialog accepts either a raw connection string or individual fields; switch with `←`/`→` + `Space` on
*Mode*. *Fields* shows the fields of the profile's engine:

- SQL Server: server, port, database, authentication (SQL login or integrated), user, password, *Encrypt* and
  *Trust server certificate*.
- PostgreSQL: host, port (5432 by default), database, user, password and *SSL Mode* (`Disable`, `Allow`, `Prefer`,
  `Require`, `Verify CA`, `Verify Full`).

Strings with settings the form cannot show stay in connection string mode. A `postgres://` or `postgresql://` URI is
read as a PostgreSQL connection string wherever a connection string is accepted, so it also works with `-c` and
`connections add`; in a URI a password with `@`, `:` or `/` must be percent-encoded, and extra settings such as
`?sslmode=require` are kept. When the connection names a database, the schema tree shows only that database; otherwise
it lists every database you can access.

### Writing queries

The editor highlights the SQL of the connected engine, numbers its lines and completes names from the database while
you type:

| You type | It suggests |
| --- | --- |
| `FROM cu`, `JOIN cu` | Tables, views, functions and synonyms (a `dbo` name without its schema unless another schema has the same name) |
| `JOIN ` | Tables related by a foreign key, with an alias and the condition: `orders o ON o.customer_id = c.id` |
| `ON ` | The foreign key condition with the tables joined before |
| `EXEC get` | Procedures |
| `sales.` | The objects of that schema |
| `c.` (an alias or table) | Its columns, with their type |
| `em` elsewhere | Columns of the statement's tables, their aliases and keywords |
| `archive.` / `archive.dbo.` | Schemas / objects of another database |

Tables and `alias.column` names the database does not have are underlined in red once you leave the word and pause
typing. Temporary tables, CTEs, tables the script creates and system views are never marked. Names load in the background the first
time they are needed, without changing the current database; `r` in the schema panel reloads them.

A synonym behaves like the table or view it points to, in this database or another one on the same server: `c.`
completes that table's columns, `JOIN ` suggests its foreign keys, and its unknown columns are underlined. A synonym
for an object on a linked server is completed by name only.

Completion follows the connection's engine: a `dbo` name is completed without its schema in SQL Server and a `public`
one in PostgreSQL, identifiers are quoted with `[...]` or with `"..."`, and the keywords and types offered are the
engine's own (`LIMIT`, `RETURNING`, `ILIKE`, `jsonb`, `uuid` for PostgreSQL). Cross-database names (`archive.dbo.users`)
and synonyms are SQL Server's; a PostgreSQL connection reaches only the current database.

Saving keeps the file's encoding and line endings, so scripts from SSMS (UTF-16 or UTF-8 with BOM, CRLF) round-trip
unchanged. Quitting or replacing the editor contents asks first when the open file has unsaved changes.

#### SQL dialects

The script is sent as written; only a few things differ by engine:

| What | SQL Server | PostgreSQL |
| --- | --- | --- |
| Batch separator | `GO` and `GO n` separate batches | No `GO`: the whole script runs as one batch |
| Schema of an unqualified name | `dbo` | `public` |
| Identifier quotes | `[name]` | `"name"` |

### Results and row limit

Each result set fetches the first 1000 rows to keep memory bounded; press `m` in the results panel to change the
limit or choose `all` (it applies to the next run). One million rows of three columns take about 220 MB, and running
again releases the previous results first. When the batch is a single `SELECT`, the server stops once the limit is
reached; any other batch reads and discards the remaining rows, so every statement still runs.

`x` exports the current result set to CSV (UTF-8 with BOM, so Excel keeps accents). A capped result set is exported
by running its batch again and streaming every row to the file; it asks first, because the batch's side effects run
again too. `Ctrl+K` cancels and removes the partial file. **Copy** (`Alt+C`) in the same dialog puts the CSV on the
clipboard instead, without the BOM.

Name the file `.xlsx` to export an Excel workbook instead: one sheet with a bold, frozen header row. Numbers, dates and
bits become typed cells and `NULL` an empty cell; integers and decimals with more than 15 digits stay text, so Excel does
not round them. A sheet holds at most 1,048,575 rows: larger results fail and need CSV.

`y` copies the selected cell's value. To copy several, select them with `Shift`+arrows (`Ctrl+A` selects all):
they are copied as tab-separated rows, which paste into a spreadsheet. `NULL` is copied as empty.

### Editing results

The results of a lone `SELECT` can be edited in place, like in DataGrip. `e` (or `Enter`) on a cell asks for its new
value, checked against the column's type; the new value shows in yellow and the title counts the unsaved changes.
`s` shows the script that saves them and runs it once you confirm (`y`); nothing is written before that.

- Each changed row is updated by its primary or unique key, so the result must include every key column. Columns
  computed by the query, identity, computed and rowversion columns, tables without a key, and a table the query
  reads more than once (a self-join) stay read-only, and editing one says why.
- The script is one transaction: if any row was deleted or its key changed since the query ran, it rolls back and
  nothing is saved. The changes stay pending, so they can be fixed or undone (`u` / `U`).
- Saving is refused while a transaction you opened (`BEGIN TRANSACTION`) is still open in the session.
- Running another query or quitting with unsaved edits asks first.

### File picker

Every path (open, save, export) goes through a file picker: `Tab` completes the typed path and the list below shows
the folders and matching files, filtering as you type. `↓` moves into the list, where `j`/`k` move, `Enter`/`l` opens
a folder or picks a file, `h`/`Backspace` goes up and `k` on the first row returns to the path. A name without
extension gets the expected one (`.sql`, `.csv`, `.bacpac`).

## Headless mode (scripts and agents)

```bash
lazytsql query -c dev -q "SELECT TOP 5 * FROM dbo.users" --json
lazytsql query -c dev -f migration.sql                                  # GO batches, stops at the first failing batch
lazytsql query -c dev -q "SELECT * FROM dbo.users" --csv > users.csv    # rows on stdout, messages on stderr
echo "SELECT 1" | lazytsql query -c dev --json
lazytsql schema -c dev -d app --json              # tables, views, procedures, functions
lazytsql schema -c dev -d app dbo.users --json    # columns
lazytsql schema -c dev -d app dbo.get_users       # routine definition
lazytsql databases -c dev
lazytsql connections list
lazytsql connections remove dev

lazytsql query -c pg -q "SELECT * FROM public.users LIMIT 5" --json                  # a PostgreSQL profile
lazytsql query -c 'Host=localhost;Port=5432;Database=app;Username=app;Password=x' \
  --provider postgres -q "SELECT 1"                                                 # a raw keyword string
lazytsql schema -c pg -d app public.users --json                                    # columns
```

| Option | Meaning |
| --- | --- |
| `-c`, `--connection` | Saved name or raw connection string; defaults to `$LAZYTSQL_CONNECTION` |
| `-d`, `--database` | Database to use |
| `-m`, `--max-rows` | Rows per result set (default 1000) |
| `-t`, `--timeout` | Command timeout in seconds (default 30) |
| `--provider` | Engine of the connection: `sqlserver` (default) or `postgres`. A saved profile remembers its own engine and a `postgres://` URI says it by itself. |
| `--json` / `--csv` | Output format; text by default |

Exit codes: `0` success, `1` SQL errors, `2` usage or connection errors.

`query --json` output:

```json
{"success":false,"batches":[{"startLine":3,"elapsedMs":5.9,"recordsAffected":-1,
  "messages":[{"level":"error","number":208,"severity":16,"line":3,"text":"Invalid object name 'nope'."}],
  "resultSets":[{"columns":[{"name":"id","type":"int"}],"rows":[[1]],"truncated":false}]}]}
```

`line` is the line in the submitted script, not in the batch. Numbers and decimals stay JSON numbers; binary
values are `0x...` strings.

## Backups with .bacpac

A `.bacpac` holds a whole database, schema and data. It is SQL Server's format, so `export` and `import` (and `x`/`i`
in the TUI) are SQL Server only: a PostgreSQL connection refuses them with exit code 2 instead of running sqlpackage.
lazytsql runs
[sqlpackage](https://learn.microsoft.com/sql/tools/sqlpackage/sqlpackage) for it, so install that first:

```bash
dotnet tool install -g microsoft.sqlpackage
```

```bash
lazytsql export -c dev -d app app.bacpac         # the database to a file
lazytsql import -c dev -d app_copy app.bacpac    # the file into a new, empty database
```

In the TUI, select a database in the schema panel and press `x` to export it, or press `i` to import a file; its
progress shows in the messages panel and `Ctrl+K` cancels.

- `-d` defaults to the connection's database. An import needs a database that does not exist or is empty.
- An export is written next to the target and replaces it only when complete, so a failed or cancelled export
  keeps the previous file. A cancelled import may leave a partially imported database.
- The connection string reaches sqlpackage through a temporary file only you can read, never on the command line.
  sqlpackage cannot read a double quote (`"`) there, so a password containing one is refused.
- sqlpackage is found on the `PATH`, in `~/.dotnet/tools`, or at `$LAZYTSQL_SQLPACKAGE`.

## Activity log

Everything lazytsql does is kept on disk so you can look back at it: each SQL script run (TUI and `query`), the
server messages and errors, connections, exports, imports and saved scripts. One file per day:

```bash
cat ~/.local/state/lazytsql/logs/2026-10-28.log
```

```text
2026-10-28 23:01:17.287 -05:00 [tui] Running on dev › shop:
    SELECT name FROM sys.databases
2026-10-28 23:01:17.380 -05:00 [tui] Done in 32 ms.
2026-10-28 23:01:10.807 -05:00 [cli] ✗ Login failed for user 'sa'.
```

- Files are readable only by you and are deleted after 30 days.
- Connection strings are never written; entries name the saved connection or the server. The SQL itself is logged as
  run, so avoid literal secrets in scripts you run.
- On Windows the logs live in `%LOCALAPPDATA%\lazytsql\logs`.

## Configuration reference

| Setting | Purpose |
| --- | --- |
| `$XDG_CONFIG_HOME/lazytsql/connections.json` (default `~/.config/lazytsql/connections.json`) | Saved connections and the engine each one belongs to, created with owner-only permissions |
| `$XDG_CONFIG_HOME/lazytsql/folders.json` | The folders shown in the files panel |
| `$XDG_STATE_HOME/lazytsql/layout` | Panel sizes set with `Alt`+arrows |
| `${VAR}` inside a connection string | Replaced by that environment variable when connecting, so secrets stay out of the file |
| `LAZYTSQL_CONNECTION` | Connection used when `-c` is not given |
| `LAZYTSQL_SQLPACKAGE` | Path to sqlpackage when it is not on the `PATH` or in `~/.dotnet/tools` |
| `$XDG_STATE_HOME/lazytsql/logs` (default `~/.local/state/lazytsql/logs`) | Activity log, one file per day, kept 30 days |
| `LAZYTSQL_LOG_DIR` | Write the activity log to another directory |
| `LAZYTSQL_NO_UPDATE_CHECK` | Set to `1` to stop the TUI from checking NuGet.org for a newer release |

The UI keeps the terminal's background and uses its 16 ANSI colors, so it follows your terminal theme.

## Troubleshooting

| Symptom | Fix |
| --- | --- |
| `lazytsql: command not found` after `dotnet tool install` | Add `~/.dotnet/tools` to your `PATH` and open a new terminal. |
| `Globalization Invariant Mode is not supported` or ICU errors on Linux | Install ICU: `sudo apt install libicu-dev` (Debian/Ubuntu) or `sudo dnf install libicu` (Fedora). |
| `The certificate chain was issued by an authority that is not trusted` | Add `TrustServerCertificate=true` to the connection string (development servers with self-signed certificates). |
| `sqlpackage not found` | `dotnet tool install -g microsoft.sqlpackage`, or set `LAZYTSQL_SQLPACKAGE` to its path. |
| `Ctrl+C` copies or `Ctrl+V` pastes nothing on Linux | lazytsql uses the clipboard with `wl-copy`/`wl-paste` (Wayland), `xclip` or `xsel`; install one of them (`wl-clipboard` on Wayland), or use the terminal's paste (`Ctrl+Shift+V`). |
| A terminal paste ran as shortcuts | Some terminals and multiplexers split the paste's start marker; lazytsql waits briefly after `Esc` to recover it, so a paste that still runs as keys means the split was longer. Use `Ctrl+V` instead. |
| Import fails with `contains one or more user objects` | Import into a new database name; sqlpackage only imports into an empty database. |

Integrated (Windows) and Microsoft Entra ID authentication are not yet verified in the native binary.

## Development

```bash
dotnet test
```

SQL Server integration tests run when `LAZYTSQL_TEST_CONNECTION` points at a disposable server; the `.bacpac` round
trip also needs sqlpackage:

```bash
docker run -d --name lazytsql-dev-test -e ACCEPT_EULA=Y -e 'MSSQL_SA_PASSWORD=LazyTsql_Dev_2026!' \
  -p 14339:1433 mcr.microsoft.com/mssql/server:2022-latest
export LAZYTSQL_TEST_CONNECTION='Server=localhost,14339;User Id=sa;Password=LazyTsql_Dev_2026!;TrustServerCertificate=true'
dotnet test
```

PostgreSQL integration tests run when `LAZYTSQL_TEST_POSTGRES_CONNECTION` points at a disposable server, in the same
connection string form:

```bash
docker run -d --name lazytsql-pg-test -e POSTGRES_PASSWORD=LazyTsql_Dev_2026! -p 54329:5432 postgres:17
export LAZYTSQL_TEST_POSTGRES_CONNECTION='Host=localhost;Port=54329;Database=postgres;Username=postgres;Password=LazyTsql_Dev_2026!'
dotnet test
```

Layout: `LazyTsql.Core` (domain and ports, no dependencies), `LazyTsql.SqlServer` (SqlClient and sqlpackage
adapters), `LazyTsql.Postgres` (Npgsql adapters), `LazyTsql` (CLI, JSON/text output, Terminal.Gui TUI).

### Releases

Every push to `main` runs `.github/workflows/release.yml`:

1. The test suite against a SQL Server container, with sqlpackage installed.
2. A native AOT build on Linux (x64 and arm64), Windows and macOS (arm64), each on its own OS.
3. Version `0.1.<run number>` published as a GitHub release with `lazytsql-<platform>` archives, and as the
   `lazytsql` .NET tool on NuGet.org (one package per platform plus the one users install).

Publishing to NuGet.org uses NuGet trusted publishing (GitHub OIDC, with no long-lived API key): it requires a trusted
publishing policy on nuget.org (owner `carandev`, repository `lazytsql`, workflow `release.yml`) and the repository
secret `NUGET_USER` set to the nuget.org profile name.

## License

[MIT](LICENSE)
