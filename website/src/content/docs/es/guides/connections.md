---
title: Conexiones
description: Guarda conexiones para SQL Server o PostgreSQL desde la TUI o la línea de comandos, mantén las contraseñas fuera del archivo y elige qué bases de datos aparecen.
---

lazytsql habla con SQL Server y con PostgreSQL. Una conexión guardada pertenece a un motor, y una cadena de conexión
directa indica cuál es por su forma o con `--provider`.

## Guardar conexiones

Desde la línea de comandos:

```bash
lazytsql connections add dev 'Server=localhost,1433;Database=app;User Id=sa;Password=${DEV_DB_PASSWORD};TrustServerCertificate=true'
lazytsql connections list
lazytsql connections remove dev
```

Desde la TUI, en el panel de conexiones (`1`): `a` agrega, `e` edita, `d` elimina (tras confirmar) y `Enter`
conecta.

Cada perfil guarda su motor. Un perfil guardado antes de que existiera el selector *Provider* es de SQL Server, así que
un `connections.json` existente sigue funcionando. `connections add` no tiene opción de motor: guarda un perfil de SQL
Server, salvo que la cadena sea una URI `postgres://` o `postgresql://`, que ya es PostgreSQL. Para guardar un perfil
de PostgreSQL a partir de una cadena con palabras clave, agrégalo desde la TUI.

Las conexiones se guardan en `~/.config/lazytsql/connections.json` (o `$XDG_CONFIG_HOME/lazytsql/connections.json`),
legible solo por ti. Consulta [almacenamiento](/lazytsql/es/internals/storage/) para ver el formato.

## El formulario de conexión

*Provider* elige el motor, *SQL Server* o *PostgreSQL*, y *Mode* elige cómo se escribe la cadena; cambia entre las
opciones de cualquiera de los dos con `←`/`→` y `Space`.

- **Connection string**: cualquier cadena de conexión del motor elegido. También se acepta una URI `postgres://` o
  `postgresql://`.
- **Fields**: los campos del motor elegido.
  - SQL Server: servidor, puerto, base de datos, autenticación (inicio de sesión de SQL o integrada), usuario,
    contraseña, *Encrypt* y *Trust server certificate*.
  - PostgreSQL: host, puerto (5432 por defecto), base de datos, usuario, contraseña y *SSL Mode* (`Disable`, `Allow`,
    `Prefer`, `Require`, `Verify CA`, `Verify Full`).

Una cadena de conexión con opciones que el formulario no puede mostrar se abre en modo de cadena de conexión, así que editarla nunca
las descarta. El campo de contraseña está enmascarado.

## Cadenas de conexión de PostgreSQL

Las dos formas funcionan en el diálogo y con `-c`, pero solo la URI dice por sí misma que es PostgreSQL. La forma con
palabras clave necesita *PostgreSQL* en el selector *Provider* del diálogo o `--provider postgres` en la línea de
comandos, porque `connections add` no tiene opción de motor:

```text
Host=localhost;Port=5432;Database=app;Username=user;Password=${PG_PASSWORD};SSL Mode=Prefer
```

```text
postgres://user:password@localhost:5432/app
```

*SSL Mode* es `Prefer` por defecto, que usa TLS cuando el servidor lo ofrece. El formulario lee `Server` o `Host`,
`User Id` o `Username`, y las grafías habituales de contraseña y base de datos. Una URI se lee como una cadena de
conexión en sí misma, así que `lazytsql -c 'postgres://app@localhost:5432/app'` se conecta a PostgreSQL sin guardar nada.
Codifica con porcentajes `@`, `:` y `/` en la contraseña de una URI, o escribe esa conexión con palabras clave; los
ajustes extra van en la cadena de consulta, como `?sslmode=require`.

## Mantener las contraseñas fuera del archivo

Escribe `${VAR}` en cualquier parte de una cadena de conexión, para cualquiera de los dos motores, y lazytsql lo
reemplaza por esa variable de entorno al conectarse:

```bash
export DEV_DB_PASSWORD='s3cret'
lazytsql connections add dev 'Server=db;User Id=app;Password=${DEV_DB_PASSWORD}'
```

El archivo conserva `${DEV_DB_PASSWORD}`; una variable no definida produce un error al conectarse.

## Elegir una conexión

`-c` acepta un nombre guardado (sin distinguir mayúsculas y minúsculas) o una cadena de conexión directa. Sin `-c`, se usa `LAZYTSQL_CONNECTION`:

```bash
lazytsql -c dev
lazytsql -c 'Server=localhost;Database=app;Integrated Security=true'
lazytsql -c 'postgres://app@localhost:5432/app'
LAZYTSQL_CONNECTION=dev lazytsql query -q "SELECT 1"
```

`--provider sqlserver|postgres` indica el motor de una cadena directa con palabras clave, para `query`, `schema`,
`databases` y los comandos `export`/`import`, y para la primera conexión de la TUI:

```bash
lazytsql query -c 'Host=localhost;Database=app;Username=app' --provider postgres -q "SELECT 1"
```

El motor se decide en este orden: una URI `postgres://` o `postgresql://` es PostgreSQL, luego un perfil guardado
conserva el motor con el que se guardó, y solo después cuenta `--provider` (SQL Server cuando nada indica lo
contrario).

Los mensajes y el registro de actividad nombran la conexión por su nombre guardado o por su host, nunca por la cadena de conexión,
porque puede contener una contraseña.

## Qué bases de datos aparecen

Cuando la conexión indica una base de datos (`Database=` o `Initial Catalog=`, en cualquiera de los dos motores), el
panel de esquema muestra solo esa base de datos. De lo contrario, lista todas las bases de datos en línea a las que
tienes acceso.

## Cifrado

En SQL Server, *Encrypt* está activado de forma predeterminada y *Trust server certificate* acepta un certificado de
servidor que ninguna autoridad de confianza firmó, algo habitual en los servidores de desarrollo; déjalo desactivado
para servidores a los que llegas por redes que no controlas. En PostgreSQL esa misma elección es *SSL Mode*: `Prefer`
(el valor por defecto) usa TLS cuando el servidor lo ofrece, `Require` rechaza un servidor que no lo tenga, y `Verify CA`
/ `Verify Full` además comprueban el certificado del servidor contra tus autoridades de confianza. Consulta
[seguridad](/lazytsql/es/internals/security/).

La autenticación integrada (Windows) y la de Microsoft Entra ID todavía no están verificadas en el binario nativo.

## Diferencias de dialecto

lazytsql envía el script tal como está escrito. Tres diferencias conviene conocerlas:

| Qué | SQL Server | PostgreSQL |
| --- | --- | --- |
| Separador de lotes | `GO` y `GO n` separan lotes | No hay `GO`: todo el script se ejecuta como un solo lote |
| Esquema de un nombre sin esquema | `dbo` | `public` |
| Comillas de identificadores | `[nombre]` | `"nombre"` |

Por eso un script de PostgreSQL traído de otro sitio se ejecuta como un solo lote: un error detiene el resto y una línea
`GO` se envía al servidor como SQL. Escribir `public.users` en vez de `dbo.users` y entrecomillar con `"..."` mantiene el
script portable. `SELECT TOP (n)` hay que escribirlo como `LIMIT n`, y la exportación e importación de `.bacpac` siguen
siendo solo de SQL Server (consulta [respaldos](/lazytsql/es/guides/bacpac/)). Otras dos funciones de SQL Server no
tienen equivalente: los nombres entre bases de datos (`archive.dbo.users`) y los sinónimos, porque una conexión de
PostgreSQL llega solo a la base de datos actual.
