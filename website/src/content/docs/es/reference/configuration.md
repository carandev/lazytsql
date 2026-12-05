---
title: Configuración
description: Todos los archivos y variables de entorno que lazytsql lee o escribe.
---

lazytsql no tiene archivo de ajustes: se configura con variables de entorno y guarda dos tipos de archivos.

## Archivos

| Ruta | Contiene | Permisos (Linux, macOS) |
| --- | --- | --- |
| `$XDG_CONFIG_HOME/lazytsql/connections.json` (por defecto `~/.config/lazytsql/connections.json`) | Conexiones guardadas y el motor al que pertenece cada una | Solo el propietario (0600) |
| `$XDG_CONFIG_HOME/lazytsql/folders.json` | Las carpetas que muestra el panel de archivos | |
| `$XDG_STATE_HOME/lazytsql/logs/<date>.log` (por defecto `~/.local/state/lazytsql/logs/`) | [Registro de actividad](/lazytsql/es/guides/activity-log/), conservado 30 días | Solo el propietario (0600, directorio 0700) |
| `$XDG_STATE_HOME/lazytsql/layout` | Los tamaños de los paneles ajustados con `Alt`+flechas | |
| `$XDG_STATE_HOME/lazytsql/latest-version` | La versión más reciente vista en NuGet.org y cuándo | |

En Windows, los archivos de estado están en `%LOCALAPPDATA%\lazytsql\` y las conexiones en
`%USERPROFILE%\.config\lazytsql\connections.json`.

## Variables de entorno

| Variable | Propósito |
| --- | --- |
| `LAZYTSQL_CONNECTION` | Conexión que se usa cuando no se indica `-c`: un nombre guardado o una cadena de conexión de cualquiera de los dos motores |
| `${VAR}` en una cadena de conexión | Se reemplaza por esa variable al conectar, para que los secretos no queden en `connections.json`; funciona en cadenas de SQL Server y de PostgreSQL |
| `LAZYTSQL_SQLPACKAGE` | Ruta a sqlpackage cuando no está en el `PATH` ni en `~/.dotnet/tools` |
| `LAZYTSQL_LOG_DIR` | Escribe el registro de actividad en este directorio |
| `LAZYTSQL_NO_UPDATE_CHECK` | Cualquier valor no vacío evita que la TUI consulte NuGet.org en busca de una versión más reciente |
| `XDG_CONFIG_HOME`, `XDG_STATE_HOME` | Directorios base estándar para los archivos anteriores |

## Valores por defecto que conviene conocer

| Ajuste | TUI | Línea de comandos |
| --- | --- | --- |
| Motor de una conexión | El del perfil; lo guarda el selector *Provider* del diálogo | El del perfil guardado; una URI `postgres://` o `postgresql://` es PostgreSQL; si no, `--provider`, que por defecto es `sqlserver` |
| Puerto y TLS de PostgreSQL | 5432 y `Prefer` en el modo de campos; el diálogo los guarda en la cadena | Lo que diga la cadena de conexión; si no, los valores por defecto de Npgsql (5432, `Prefer`) |
| Filas por conjunto de resultados | 1000, cámbialo con `m` (`all` para todas las filas) | 1000, cámbialo con `--max-rows` (al menos 1) |
| Tiempo de espera del comando | Ninguno; cancela con `Ctrl+K` | 30 segundos, cámbialo con `--timeout` |
| Codificación CSV | UTF-8 con BOM (para Excel) | UTF-8 sin BOM (para tuberías) |
