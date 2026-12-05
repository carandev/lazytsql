---
title: Modo headless
description: Ejecuta consultas, lee el esquema y administra conexiones desde scripts, trabajos de CI y agentes de programación, con salida JSON o CSV y códigos de salida significativos.
---

Todos los comandos, salvo la TUI, escriben en stdout y terminan, así que lazytsql encaja en scripts de shell, trabajos de CI y agentes
de programación que necesitan consultar una base de datos.

## Consultas

```bash
lazytsql query -c dev -q "SELECT TOP 5 * FROM dbo.users" --json
lazytsql query -c dev -f migration.sql                                  # GO batches, stops at the first failing batch
lazytsql query -c dev -q "SELECT * FROM dbo.users" --csv > users.csv    # rows on stdout, messages on stderr
echo "SELECT 1" | lazytsql query -c dev --json                          # SQL from stdin
lazytsql query -c pg -q "SELECT * FROM public.users LIMIT 5" --json     # un perfil de PostgreSQL
```

El SQL viene de `-q`; si no, de `-f`; si no, de stdin cuando está redirigido. Los lotes se ejecutan en orden y se detienen en el primero
con un error, exactamente como en la TUI.

Una conexión guardada lleva su motor consigo. Una cadena directa lo indica por su forma o con `--provider`, así que una
cadena de PostgreSQL con palabras clave necesita la opción:

```bash
lazytsql query -c 'Host=localhost;Port=5432;Database=app;Username=app;Password=${PG_PASSWORD}' \
  --provider postgres -q "SELECT 1"
lazytsql query -c 'postgres://app@localhost:5432/app' -q "SELECT 1"      # la URI ya es PostgreSQL
```

| Opción | Significado | Predeterminado |
| --- | --- | --- |
| `-c`, `--connection` | Nombre guardado o cadena de conexión directa | `$LAZYTSQL_CONNECTION` |
| `--provider` | Motor de una cadena de conexión directa: `sqlserver` o `postgres` | `sqlserver` |
| `-d`, `--database` | Base de datos a la que cambiar antes de ejecutar | La de la conexión |
| `-m`, `--max-rows` | Filas por conjunto de resultados; debe ser al menos 1 | 1000 |
| `-t`, `--timeout` | Tiempo de espera del comando en segundos | 30 |
| `--json` / `--csv` | Formato de salida | Texto |

## Formatos de salida

- **Texto** (predeterminado): conjuntos de resultados como tablas alineadas (columnas limitadas a 40 caracteres) y mensajes en formato sqlcmd,
  `Msg 208, Level 16, Line 3: Invalid object name 'nope'.` Los mensajes de PostgreSQL conservan ese formato, con el número
  tomado de la clase del SQLSTATE (sus dos primeros dígitos) y el nivel traducido a la escala de SQL Server.
- **JSON** (`--json`): un documento con cada lote, sus mensajes y sus conjuntos de resultados. La estructura está en la
  [referencia de JSON](/lazytsql/es/reference/json-output/). Los errores que detienen el comando, como un inicio de sesión fallido, también son
  JSON: `{"success":false,"error":"..."}`.
- **CSV** (`--csv`): solo filas en stdout, un bloque por conjunto de resultados separado por una línea en blanco; los mensajes van a stderr.
  Sin BOM, así que se canaliza limpiamente hacia otras herramientas.

## Esquema

```bash
lazytsql databases -c dev                         # databases you can access
lazytsql schema -c dev -d app --json              # tables, views, procedures, functions
lazytsql schema -c dev -d app dbo.users --json    # columns of a table or view
lazytsql schema -c dev -d app dbo.get_users       # definition of a procedure or function
lazytsql schema -c dev -d app users               # no schema means dbo
lazytsql schema -c pg -d app public.users --json  # en PostgreSQL, sin esquema significa public
```

## Diferencias de dialecto

lazytsql envía el SQL tal como está escrito y solo cambia lo que escribe él mismo:

| Qué | SQL Server | PostgreSQL |
| --- | --- | --- |
| Separador de lotes | `GO` y `GO n` separan lotes | No hay `GO`: todo el script es un solo lote, así que un error detiene el resto |
| Esquema de un nombre sin esquema | `dbo` | `public` |
| Comillas de identificadores | `[nombre]` | `"nombre"` |

La tecla `s` de la TUI también escribe la sintaxis del motor (`SELECT TOP (100)` o `LIMIT 100`). La exportación e
importación de `.bacpac` son la excepción: existen solo para SQL Server, así que una conexión de PostgreSQL las rechaza
con el código de salida `2`.

## Conexiones

```bash
lazytsql connections list
lazytsql connections add dev 'Server=...;Password=${DEV_DB_PASSWORD}'
lazytsql connections add pg 'postgres://app:${PG_PASSWORD}@localhost:5432/app'
lazytsql connections remove dev
```

`connections add` no tiene `--provider`: guarda un perfil de SQL Server, salvo que la cadena sea una URI `postgres://`
o `postgresql://`, que ya es PostgreSQL. Un perfil de PostgreSQL a partir de una cadena con palabras clave se agrega en
la TUI, donde el diálogo tiene un selector *Provider*.

## Códigos de salida

| Código | Significado |
| --- | --- |
| `0` | Éxito |
| `1` | El SQL se ejecutó y al menos un lote tuvo un error, o sqlpackage falló |
| `2` | Error de uso, comando desconocido, la conexión falló, o `export`/`import` en una conexión de PostgreSQL |

## Uso desde un agente de programación

La salida `--json` está pensada para que la lean programas: los números de línea apuntan al script enviado, los números siguen siendo números,
los valores binarios son cadenas `0x...` y `truncated` indica cuándo un conjunto de resultados alcanzó el límite de filas. Un ciclo típico de un agente:

```bash
lazytsql schema -c dev -d app --json                  # discover tables
lazytsql schema -c dev -d app dbo.orders --json       # read columns
lazytsql query -c dev -d app -q "SELECT TOP 20 * FROM dbo.orders" --json
```
