---
title: Connections
description: Save connections for SQL Server or PostgreSQL from the TUI or the command line, keep passwords out of the file, and choose which databases appear.
---

lazytsql talks to SQL Server and PostgreSQL. A saved connection belongs to one engine, and a raw connection string
says which one it is by its form or with `--provider`.

## Saving connections

From the command line:

```bash
lazytsql connections add dev 'Server=localhost,1433;Database=app;User Id=sa;Password=${DEV_DB_PASSWORD};TrustServerCertificate=true'
lazytsql connections list
lazytsql connections remove dev
```

From the TUI, in the connections panel (`1`): `a` adds, `e` edits, `d` deletes (after confirming) and `Enter`
connects.

Every profile stores its engine. A profile saved before the *Provider* selector existed is SQL Server, so an existing
`connections.json` keeps working. `connections add` has no provider option: it saves a SQL Server profile, unless the
string is a `postgres://` or `postgresql://` URI, which is PostgreSQL by itself. To save a PostgreSQL profile from a
keyword string, add it from the TUI.

Connections are stored in `~/.config/lazytsql/connections.json` (or `$XDG_CONFIG_HOME/lazytsql/connections.json`),
readable only by you. See [storage](/lazytsql/internals/storage/) for the format.

## The connection form

*Provider* picks the engine, *SQL Server* or *PostgreSQL*, and *Mode* picks how the string is written; switch either
with `←`/`→` and `Space`.

- **Connection string**: any connection string of the chosen engine. A `postgres://` or `postgresql://` URI is
  accepted too.
- **Fields**: the fields of the chosen engine.
  - SQL Server: server, port, database, authentication (SQL login or integrated), user, password, *Encrypt* and
    *Trust server certificate*.
  - PostgreSQL: host, port (5432 by default), database, user, password and *SSL Mode* (`Disable`, `Allow`, `Prefer`,
    `Require`, `Verify CA`, `Verify Full`).

A connection string with settings the form cannot show opens in connection string mode, so editing never drops
them. The password field is masked.

## PostgreSQL connection strings

Both spellings work in the dialog and with `-c`, but only the URI says it is PostgreSQL anywhere. The keyword form
needs *PostgreSQL* in the dialog's *Provider* selector or `--provider postgres` on the command line, because
`connections add` has no engine option:

```text
Host=localhost;Port=5432;Database=app;Username=user;Password=${PG_PASSWORD};SSL Mode=Prefer
```

```text
postgres://user:password@localhost:5432/app
```

`SSL Mode` defaults to `Prefer`, which uses TLS when the server offers it. The form reads `Server` or `Host`, `User Id`
or `Username`, and the usual password and database spellings. A URI is read as a connection string of its own, so
`lazytsql -c 'postgres://app@localhost:5432/app'` connects to PostgreSQL without saving anything. Percent-encode `@`,
`:` and `/` in the password of a URI, or spell that connection with keywords; extra settings go in the query string, as
in `?sslmode=require`.

## Keeping passwords out of the file

Write `${VAR}` anywhere in a connection string, for either engine, and lazytsql replaces it with that environment
variable when it connects:

```bash
export DEV_DB_PASSWORD='s3cret'
lazytsql connections add dev 'Server=db;User Id=app;Password=${DEV_DB_PASSWORD}'
```

The file keeps `${DEV_DB_PASSWORD}`; an unset variable is an error at connect time.

## Choosing a connection

`-c` takes a saved name (case-insensitive) or a raw connection string. Without `-c`, `LAZYTSQL_CONNECTION` is used:

```bash
lazytsql -c dev
lazytsql -c 'Server=localhost;Database=app;Integrated Security=true'
lazytsql -c 'postgres://app@localhost:5432/app'
LAZYTSQL_CONNECTION=dev lazytsql query -q "SELECT 1"
```

`--provider sqlserver|postgres` names the engine of a raw keyword string, for `query`, `schema`, `databases` and the
`export`/`import` commands, and for the TUI's first connection:

```bash
lazytsql query -c 'Host=localhost;Database=app;Username=app' --provider postgres -q "SELECT 1"
```

The engine is decided in this order: a `postgres://` or `postgresql://` URI is PostgreSQL, then a saved profile keeps
the engine it was saved with, and only then `--provider` counts (SQL Server when nothing says otherwise).

Messages and the activity log name the connection by its saved name or its host, never by the connection string,
because it may hold a password.

## Which databases appear

When the connection names a database (`Database=` or `Initial Catalog=`, in either engine), the schema panel shows only
that database. Otherwise it lists every database you can access.

## Encryption

For SQL Server, *Encrypt* is on by default and *Trust server certificate* accepts a server certificate that no trusted
authority signed, which development servers usually have; leave it off for servers you reach over networks you do not
control. For PostgreSQL the same choice is *SSL Mode*: `Prefer` (the default) uses TLS when the server offers it,
`Require` refuses a server without it, and `Verify CA` / `Verify Full` also check the server certificate against your
trusted roots. See [security](/lazytsql/internals/security/).

Integrated (Windows) and Microsoft Entra ID authentication are not yet verified in the native binary.

## SQL dialects

lazytsql sends the script as written. Three differences are worth knowing:

| What | SQL Server | PostgreSQL |
| --- | --- | --- |
| Batch separator | `GO` and `GO n` separate batches | No `GO`: the whole script runs as one batch |
| Schema of an unqualified name | `dbo` | `public` |
| Identifier quotes | `[name]` | `"name"` |

A Postgres script pasted from somewhere else therefore runs as a single batch: an error stops the rest of it, and a
`GO` line is sent to the server as SQL. Writing `public.users` instead of `dbo.users` and quoting with `"..."` keeps
the script portable. `SELECT TOP (n)` has to be written as `LIMIT n`, and `.bacpac` export and import stay SQL Server
only (see [backups](/lazytsql/guides/bacpac/)). Two more SQL Server features have no counterpart: cross-database names
(`archive.dbo.users`) and synonyms, because a PostgreSQL connection reaches only the current database.
