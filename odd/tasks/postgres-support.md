# PostgreSQL support

Objective: full end-to-end PostgreSQL connection support — connect, execute, schema explorer, completion, inline cell editing — with a dialect-aware `LazyTsql.Core` and a provider selector in CLI and TUI, without regressing SQL Server.
Branch: `20261115-postgres-support` (from `main`). Delivery: one PR of work-unit commits; push/PR are the user's call. Runner: `dotnet test` (whole solution) and `dotnet publish` with `PublishAot=true`.

## Specs

- S1 — User request (verbatim): "Le podríamos agregar soporte para la conexión con postgresql?"
- S2 — Scope (verbatim): "Armemos el plan para hacer todo de una vez" — full end-to-end scope, not read-only or a partial spike.
- S3 — Approval (verbatim): "Si, dale".
- S4 — Provider selection, backward compatible: `ConnectionProfile` gains a provider field (default `SqlServer` so existing `connections.json` keep working). CLI gains `--provider sqlserver|postgres`; `postgres://` and `postgresql://` URIs are recognized as raw connection strings. `ConnectionResolver.DisplayName` reads `Host`/`Port`/`Database` in addition to the SQL Server keys.
- S5 — PostgreSQL connector and session: new `src/LazyTsql.Postgres` project using `Npgsql`, implementing `IDatabaseConnector` and `IDatabaseSession`. `ChangeDatabaseAsync` reopens the physical connection against the new database (Postgres cannot `USE` on the same connection). `GetSynonymsAsync` returns an empty list. `DescribeResultAsync` returns `SourceColumn` from the Npgsql column schema so inline cell editing works. `ExecuteAsync`/`StreamResultSetAsync` capture `Notice`/`PostgresException` into `ServerMessage` and honor `QueryOptions.MaxRows`.
- S6 — Dialect-aware `LazyTsql.Core`: `BatchSplitter` does not split on `GO` for Postgres and understands dollar-quoted strings `$tag$...$tag$`; tokenizer/lexer/completion carry Postgres keywords/types (`LIMIT`, `RETURNING`, `ILIKE`, `JSONB`, `UUID`, `TIMESTAMPTZ`, `SERIAL`, etc.) and quote identifiers with `"..."`; `DestructiveStatementScanner` skips `"..."` and dollar-quoted strings; `ResultEdits` and `DbObject.QualifiedName` quote with the active dialect (`"schema"."table"` vs `[schema].[table]`, default schema `public` vs `dbo`).
- S7 — TUI and CLI wiring: `ConnectionDialog` gains a provider selector (SQL Server / PostgreSQL) with Postgres fields (host, port, database, user, password, SSL mode); `MainView` resolves the connector and dialect per connection profile and logs the real engine; `HeadlessCommands` resolves the connector per profile.
- S8 — `.bacpac` stays SQL Server-only (assumption, not requested explicitly): `export`/`import` are disabled/blocked for Postgres connections rather than invoking `sqlpackage` or inventing `pg_dump`.
- S9 — NativeAOT: `dotnet publish` with `PublishAot=true` (already set in `LazyTsql.csproj`) succeeds with `Npgsql` included.

## Tasks

| ID | Specs | Route | Status | Evidence |
| --- | --- | --- | --- | --- |
| T1 | S4 | writer | done | b3e51a1 | provider enum, dialect contract, profile/store/resolver/cliargs, `SchemaModels` |
| T2 | S6 | writer | done | 6b55f1c | dialect-aware batches, tokenizer, lexer, completion, scanner, `ResultEdits` |
| T3 | S5 | writer | done | 98cce17 | `LazyTsql.Postgres` connector/session/fields/type formatter |
| T4 | S4, S7 | writer | done | 10f424c | `Program`, `MainView`, `HeadlessCommands`, `ConnectionDialog` wiring |
| T5 | S5, S8, S9 | writer | done | publish exit 0 + binary smoke; suite 582/0/38 | Postgres tests, bacpac block, NativeAOT publish, full suite green |
| T6 | S7 | writer | done | 867966d | README + website docs (en/es) for PostgreSQL, `--provider`, bacpac limitation |

Route evidence: T2 and T3 depend on the dialect/provider contract from T1; they touch disjoint surfaces (Core files vs the new Postgres project) and run in parallel. T4 depends on T1 and T3. T5 depends on all.

## Log

- L1 (2026-11-15) — "Le podríamos agregar soporte para la conexión con postgresql?"
- L2 (2026-11-15) — "Armemos el plan para hacer todo de una vez"
- L3 (2026-11-15) — "Si, dale"
- L4 (2026-11-15) — Plan approved with five units (T1–T5). Assumption recorded as S8: `.bacpac` remains SQL Server-only; Postgres export/import out of scope. No Engram save tool is injected in this session, so the Engram mirror is pending and the file `odd/tasks/postgres-support.md` is the source of truth.
- L5 (2026-11-15) — T1 done (commit b3e51a1): `DatabaseProvider` + `SqlDialect` contract, `ConnectionProfile.Provider` (default SqlServer), `DbObject.QualifiedNameFor(dialect)`, `ConnectionResolver` `postgres://` URIs + `Host`/`Port`/`Database`, `CliArguments --provider`. Full `dotnet test`: 475 passed, 0 failed, 23 skipped (pre-existing Docker-dependent SqlServer tests).
- L6 (2026-11-15) — T2 done (commit 6b55f1c): dialect-aware `BatchSplitter`, `SqlTokenizer`, `SqlLexer`, `SqlCompletion`, `DestructiveStatementScanner`, `ResultEdits`, `SqlValue`; SQL Server unchanged as default; Postgres additive (no `GO`, `"..."` identifiers, `$$...$$`/`$tag$...$tag$`, keyword/type sets, `public` default, `BEGIN`/`DO`/`COMMIT` edit scripts with `GET DIAGNOSTICS` row guard). Full `dotnet test`: 525 passed, 0 failed, 23 skipped. Slice boundary: T1+T2 = 1475 authored lines across 2 commits; delivery shape chosen at publish time.
- L7 (2026-11-15) — T3 done (commit 98cce17): `LazyTsql.Postgres` on Npgsql 9.0.5, `PostgresConnector`/`PostgresSession`/`PostgresConnectionFields`/`PostgresTypeFormatter`; added to slnx with gated test project. Full `dotnet test`: 560 passed, 0 failed, 38 skipped (15 gated Postgres integration + 23 Docker SqlServer). Gap: the 15 Postgres integration tests never ran against a live server; catalog queries and `DescribeResultAsync` remain unverified until `LAZYTSQL_TEST_POSTGRES_CONNECTION` is provided.
- L8 (2026-11-15) — T4 done (commit 10f424c): provider resolution and dialect threading wired through CLI and TUI (`DatabaseProviders.Connector`, `ConnectionResolver.ResolveProvider`/`ForOpen` for `postgres://` URIs, per-provider connector, engine in connect log, `LIMIT` vs `TOP`, dialect-aware scanner/`ResultEdits`/completion/`CellEditDialog`, `public` vs `dbo` defaults, export/import refused for Postgres). Full `dotnet test`: 582 passed, 0 failed, 38 skipped.
- L9 (2026-11-15) — Added T6 (docs) per the ODD rule to update docs that describe changed commands/options: README and website guides/reference must mention PostgreSQL, `--provider`, and the `.bacpac` SQL Server-only limitation.
- L10 (2026-11-15) — T5 done: `dotnet publish -c Release -r linux-x64 --self-contained true` succeeded (exit 0) with Npgsql 9.0.5 included; only the pre-existing `IL2104`/`IL3053` warnings from `System.Configuration.ConfigurationManager` and `Microsoft.Data.SqlClient` (already in `WarningsNotAsErrors`), none from Npgsql. Native binary runs (`--version` → 0.1.0; `--help` shows both engines + `--provider`). Full `dotnet test`: 582 passed, 0 failed, 38 skipped. T6 done (commit 867966d): README + en/es website docs updated; in-app key help marks `.bacpac` SQL Server-only and the SELECT key engine-neutral.
- L11 (2026-11-15) — Known remaining gaps (reported, not blocking): the 15 Postgres integration tests are gated on `LAZYTSQL_TEST_POSTGRES_CONNECTION` and have never run against a live server (catalog queries and `DescribeResultAsync` unverified at runtime); `website/src/components/diagrams/Architecture.astro` still draws only the SQL Server layer; `internals/build-and-release.mdx`, `internals/development.md` and `guides/activity-log.md` (en/es) still describe only SQL Server test/build/activity examples.
- L12 (2026-11-15) — Independent verifier (`gentle-ai-verify`) found 6 defects; all fixed in commit 5f7fa79: F1 `GetColumnsAsync` selected a missing `pk.is_key` column (blocker), F2 `connections add` saved a `postgres://` URI with provider SqlServer (blocker), F3 computed `Dialect` was serialized into connections.json (bloat), F4 inline edit broke on a value containing `$$`, F5 `RAISE EXCEPTION` misread `%` as a format placeholder, F6 docstring claimed an open-transaction guard Postgres does not have. Full `dotnet test` after fixes: 586 passed, 0 failed, 38 skipped.
- L13 (2026-11-15) — "Ya se está corriendo una base de datos con docker podrías hacer las pruebas con esa". Ran the gated suite against the `traguemos-postgres` container (PostgreSQL 17.12): 51 passed, 0 failed, 0 skipped. The tests only create/drop their own `lazytsql_*` databases. Teardown was leaking those databases (5 left after one run); fixed by clearing pools, using `DROP DATABASE ... WITH (FORCE)`, and failing on drop errors. Rerun: 51/0/0, 0 leftovers. CLI smoke with a `postgres://` URI: `databases`, `query`, `schema` exit 0; `export` refused with exit 2; password not found in the activity log.
