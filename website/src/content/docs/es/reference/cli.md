---
title: Línea de comandos
description: Todos los comandos y opciones de lazytsql, tal como los muestra lazytsql --help.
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

## Comandos

| Comando | Qué hace | Salida |
| --- | --- | --- |
| *(ninguno)* | Abre la TUI. Una ruta `.sql` la abre en el editor; un directorio la abre en el panel de archivos. | |
| `query` | Ejecuta SQL desde `-q`, `-f` o stdin, lote por lote, y se detiene en el primer lote que falla | Texto, `--json` o `--csv` |
| `schema` | Lista objetos; con `<schema.object>`, las columnas de una tabla o la definición de una rutina | Texto o `--json` (las definiciones siempre son texto) |
| `databases` | Lista las bases de datos a las que tienes acceso | Texto |
| `export` | Exporta una base de datos a `.bacpac` con sqlpackage (solo SQL Server) | Progreso en stderr |
| `import` | Importa un `.bacpac` en una base de datos nueva con sqlpackage (solo SQL Server) | Progreso en stderr |
| `connections` | Lista, agrega o elimina conexiones guardadas | Texto |

## Opciones

| Opción | Comandos | Significado |
| --- | --- | --- |
| `-c`, `--connection` | todos | Un nombre guardado (sin distinguir mayúsculas y minúsculas) o una cadena de conexión directa. Por defecto, `$LAZYTSQL_CONNECTION`. |
| `-d`, `--database` | query, schema, export, import | La base de datos que se usará. Para export/import, por defecto es la de la conexión. |
| `--provider` | TUI, query, schema, databases, export, import | Motor de una cadena de conexión directa: `sqlserver` o `postgres`. Por defecto, `sqlserver`. |
| `-q`, `--query` | query | El SQL que se ejecutará |
| `-f`, `--file` | query | Un archivo con el SQL que se ejecutará |
| `-m`, `--max-rows` | query | Filas por conjunto de resultados, al menos 1 (por defecto 1000) |
| `-t`, `--timeout` | query | Tiempo de espera del comando en segundos (por defecto 30) |
| `--json` | query, schema | Salida JSON, consulta [Salida JSON](/lazytsql/es/reference/json-output/) |
| `--csv` | query | Filas como CSV en stdout, mensajes en stderr |
| `--version` | | Muestra la versión |
| `-h`, `--help` | | Muestra el uso |

`--json` y `--csv` no se pueden combinar.

## Elegir el motor

lazytsql habla SQL Server y PostgreSQL. Una conexión guardada recuerda su motor, así que `-c <nombre>` no necesita nada
más; el motor de una cadena directa se decide en este orden: una URI `postgres://` o `postgresql://` es PostgreSQL, un
nombre guardado conserva su propio motor, y solo después cuenta `--provider`; sin ninguno de los dos, el motor es SQL
Server.

```bash
lazytsql query -c 'postgres://app:secret@localhost:5432/app' -q "SELECT 1"                  # una URI ya es PostgreSQL
lazytsql query -c 'Host=localhost;Database=app;Username=app' --provider postgres -q "SELECT 1"
lazytsql schema -c 'Host=localhost;Database=app;Username=app' --provider postgres public.users --json
```

El motor cambia lo que escribe lazytsql: los lotes (`GO` en SQL Server, un solo lote en PostgreSQL), el esquema por
defecto de un nombre sin esquema (`dbo` / `public`) y las comillas de identificadores (`[nombre]` / `"nombre"`).
`export` e `import` son solo de SQL Server, porque un `.bacpac` es el formato de SQL Server: en una conexión de
PostgreSQL imprimen `lazytsql: export/import (.bacpac) is SQL Server only.` y terminan con `2`.

## Códigos de salida

| Código | Significado |
| --- | --- |
| `0` | Éxito |
| `1` | Errores de SQL en al menos un lote, o falló sqlpackage |
| `2` | Error de uso, comando desconocido, error de conexión, o `export`/`import` en una conexión de PostgreSQL |

Cuando se indica `--json`, un error que detiene el comando se imprime como `{"success":false,"error":"<message>"}` en
stdout; de lo contrario, se imprime como `lazytsql: <message>` en stderr.
