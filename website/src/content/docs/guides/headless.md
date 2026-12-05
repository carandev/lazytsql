---
title: Headless mode
description: Run queries, read the schema and manage connections from scripts, CI jobs and coding agents, with JSON or CSV output and meaningful exit codes.
---

Every command besides the TUI writes to stdout and exits, so lazytsql fits in shell scripts, CI jobs and coding
agents that need to look at a database.

## Queries

```bash
lazytsql query -c dev -q "SELECT TOP 5 * FROM dbo.users" --json
lazytsql query -c dev -f migration.sql                                  # GO batches, stops at the first failing batch
lazytsql query -c dev -q "SELECT * FROM dbo.users" --csv > users.csv    # rows on stdout, messages on stderr
echo "SELECT 1" | lazytsql query -c dev --json                          # SQL from stdin
lazytsql query -c pg -q "SELECT * FROM public.users LIMIT 5" --json     # a PostgreSQL profile
```

The SQL comes from `-q`, else `-f`, else stdin when it is redirected. Batches run in order and stop at the first one
with an error, exactly as in the TUI.

A saved connection brings its engine with it. A raw string says it with its form or with `--provider`, so a PostgreSQL
keyword string needs the option:

```bash
lazytsql query -c 'Host=localhost;Port=5432;Database=app;Username=app;Password=${PG_PASSWORD}' \
  --provider postgres -q "SELECT 1"
lazytsql query -c 'postgres://app@localhost:5432/app' -q "SELECT 1"      # the URI is PostgreSQL by itself
```

| Option | Meaning | Default |
| --- | --- | --- |
| `-c`, `--connection` | Saved name or raw connection string | `$LAZYTSQL_CONNECTION` |
| `--provider` | Engine of a raw connection string: `sqlserver` or `postgres` | `sqlserver` |
| `-d`, `--database` | Database to switch to before running | The connection's |
| `-m`, `--max-rows` | Rows per result set; must be at least 1 | 1000 |
| `-t`, `--timeout` | Command timeout in seconds | 30 |
| `--json` / `--csv` | Output format | Text |

## Output formats

- **Text** (default): result sets as aligned tables (columns capped at 40 characters) and messages in sqlcmd format,
  `Msg 208, Level 16, Line 3: Invalid object name 'nope'.` PostgreSQL messages keep that layout, with the number taken
  from the class of the SQLSTATE (its first two digits) and the level mapped onto SQL Server's scale.
- **JSON** (`--json`): one document with every batch, its messages and result sets. The shape is in the
  [JSON reference](/lazytsql/reference/json-output/). Errors that stop the command, such as a failed login, are
  JSON too: `{"success":false,"error":"..."}`.
- **CSV** (`--csv`): rows only on stdout, one block per result set separated by a blank line; messages go to stderr.
  No BOM, so it pipes cleanly into other tools.

## Schema

```bash
lazytsql databases -c dev                         # databases you can access
lazytsql schema -c dev -d app --json              # tables, views, procedures, functions
lazytsql schema -c dev -d app dbo.users --json    # columns of a table or view
lazytsql schema -c dev -d app dbo.get_users       # definition of a procedure or function
lazytsql schema -c dev -d app users               # no schema means dbo
lazytsql schema -c pg -d app public.users --json  # no schema means public in PostgreSQL
```

## Dialect differences

lazytsql sends the SQL as written and only changes what it writes itself:

| What | SQL Server | PostgreSQL |
| --- | --- | --- |
| Batch separator | `GO` and `GO n` separate batches | No `GO`: the whole script is one batch, so an error stops the rest |
| Schema of an unqualified name | `dbo` | `public` |
| Identifier quotes | `[name]` | `"name"` |

The TUI's `s` key writes the engine's own syntax too (`SELECT TOP (100)` or `LIMIT 100`). `.bacpac` export and import
are the exception: they exist only for SQL Server, so a PostgreSQL connection refuses them with exit code `2`.

## Connections

```bash
lazytsql connections list
lazytsql connections add dev 'Server=...;Password=${DEV_DB_PASSWORD}'
lazytsql connections add pg 'postgres://app:${PG_PASSWORD}@localhost:5432/app'
lazytsql connections remove dev
```

`connections add` has no `--provider`: it saves a SQL Server profile, unless the string is a `postgres://` or
`postgresql://` URI, which is PostgreSQL by itself. A PostgreSQL profile from a keyword string is added in the TUI,
where the dialog has a *Provider* selector.

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | Success |
| `1` | The SQL ran and at least one batch had an error, or sqlpackage failed |
| `2` | Usage error, unknown command, the connection failed, or `export`/`import` on a PostgreSQL connection |

## Using it from a coding agent

`--json` output is meant to be read by programs: line numbers point at the submitted script, numbers stay numbers,
binary values are `0x...` strings, and `truncated` says when a result set hit the row limit. A typical agent loop:

```bash
lazytsql schema -c dev -d app --json                  # discover tables
lazytsql schema -c dev -d app dbo.orders --json       # read columns
lazytsql query -c dev -d app -q "SELECT TOP 20 * FROM dbo.orders" --json
```
