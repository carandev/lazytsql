---
title: Command line
description: Every lazytsql command and option, as printed by lazytsql --help.
---

```text
lazytsql [-c <connection>] [--provider sqlserver|postgres] [<file.sql> | <dir>]  Open the TUI, optionally editing a script or browsing a folder of scripts
lazytsql query  [-c <conn>] [-d <db>] [--provider sqlserver|postgres] (-q <sql> | -f <file> | stdin) [--json | --csv] [--max-rows N] [--timeout S]
lazytsql schema [-c <conn>] [-d <db>] [--provider sqlserver|postgres] [<schema.object>] [--json]
lazytsql databases [-c <conn>] [--provider sqlserver|postgres]
lazytsql export [-c <conn>] [-d <db>] [--provider sqlserver|postgres] <file.bacpac>     Export a database with sqlpackage
lazytsql import [-c <conn>] [-d <new db>] [--provider sqlserver|postgres] <file.bacpac> Import a .bacpac as a new database
lazytsql connections [list | add <name> <connection string> | remove <name>]
lazytsql --version
lazytsql --help
```

## Commands

| Command | Does | Output |
| --- | --- | --- |
| *(none)* | Opens the TUI. A `.sql` path opens it in the editor; a directory opens it in the files panel. | |
| `query` | Runs SQL from `-q`, `-f` or stdin, batch by batch, stopping at the first failing batch | Text, `--json` or `--csv` |
| `schema` | Lists objects; with `<schema.object>`, a table's columns or a routine's definition | Text or `--json` (definitions are always text) |
| `databases` | Lists the databases you can access | Text |
| `export` | Exports a database to `.bacpac` with sqlpackage (SQL Server only) | Progress on stderr |
| `import` | Imports a `.bacpac` into a new database with sqlpackage (SQL Server only) | Progress on stderr |
| `connections` | Lists, adds or removes saved connections | Text |

## Options

| Option | Commands | Meaning |
| --- | --- | --- |
| `-c`, `--connection` | all | A saved name (case-insensitive) or a raw connection string. Defaults to `$LAZYTSQL_CONNECTION`. |
| `-d`, `--database` | query, schema, export, import | The database to use. For export/import it defaults to the connection's. |
| `--provider` | TUI, query, schema, databases, export, import | Engine of a raw connection string: `sqlserver` or `postgres`. Defaults to `sqlserver`. |
| `-q`, `--query` | query | The SQL to run |
| `-f`, `--file` | query | A file with the SQL to run |
| `-m`, `--max-rows` | query | Rows per result set, at least 1 (default 1000) |
| `-t`, `--timeout` | query | Command timeout in seconds (default 30) |
| `--json` | query, schema | JSON output, see [JSON output](/lazytsql/reference/json-output/) |
| `--csv` | query | Rows as CSV on stdout, messages on stderr |
| `--version` | | Prints the version |
| `-h`, `--help` | | Prints the usage |

`--json` and `--csv` cannot be combined.

## Choosing the engine

lazytsql speaks SQL Server and PostgreSQL. A saved connection remembers its engine, so `-c <name>` needs nothing else;
the engine of a raw string is decided in this order: a `postgres://` or `postgresql://` URI is PostgreSQL, a saved name
keeps its own engine, and only then `--provider` counts; without either, the engine is SQL Server.

```bash
lazytsql query -c 'postgres://app:secret@localhost:5432/app' -q "SELECT 1"                  # a URI says it is PostgreSQL
lazytsql query -c 'Host=localhost;Database=app;Username=app' --provider postgres -q "SELECT 1"
lazytsql schema -c 'Host=localhost;Database=app;Username=app' --provider postgres public.users --json
```

The engine changes what lazytsql itself writes: batches (`GO` in SQL Server, one batch in PostgreSQL), the default
schema of an unqualified name (`dbo` / `public`) and identifier quotes (`[name]` / `"name"`). `export` and `import` are
SQL Server only, because a `.bacpac` is SQL Server's format: on a PostgreSQL connection they print
`lazytsql: export/import (.bacpac) is SQL Server only.` and exit with `2`.

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | Success |
| `1` | SQL errors in at least one batch, or sqlpackage failed |
| `2` | Usage error, unknown command, connection error, or `export`/`import` on a PostgreSQL connection |

When `--json` is given, an error that stops the command is printed as `{"success":false,"error":"<message>"}` on
stdout; otherwise it is printed as `lazytsql: <message>` on stderr.
