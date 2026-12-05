using System.Data;
using System.Diagnostics;
using LazyTsql.Core;
using LazyTsql.Core.Editing;
using LazyTsql.Core.Execution;
using LazyTsql.Core.Schema;
using Npgsql;
using Npgsql.Schema;
using SqlBatch = LazyTsql.Core.Batches.SqlBatch;

namespace LazyTsql.Postgres;

internal sealed class PostgresSession : IDatabaseSession
{
    private readonly object _gate = new();
    private NpgsqlConnection _connection;
    private List<ServerMessage>? _messageSink;
    private string? _messageText;

    public PostgresSession(NpgsqlConnection connection, string? configuredDatabase)
    {
        _connection = connection;
        ConfiguredDatabase = configuredDatabase;
        Subscribe(connection);
    }

    public string ServerVersion => _connection.ServerVersion;

    public string CurrentDatabase => _connection.Database;

    public string? ConfiguredDatabase { get; }

    public async Task<BatchResult> ExecuteAsync(SqlBatch batch, QueryOptions options, CancellationToken cancellationToken)
    {
        var resultSets = new List<ResultSet>();
        var messages = new List<ServerMessage>();
        var recordsAffected = -1;
        var stopwatch = Stopwatch.StartNew();
        BeginMessages(messages, batch.Text);

        try
        {
            await using var command = new NpgsqlCommand(batch.Text, _connection) { CommandTimeout = options.CommandTimeoutSeconds };
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
            var stopAtLimit = batch.IsSingleQuery;
            do
            {
                if (reader.FieldCount > 0)
                {
                    resultSets.Add(await ReadResultSetAsync(reader, options.MaxRows, cancellationToken));
                    if (stopAtLimit && resultSets[^1].IsTruncated)
                    {
                        // Nothing follows a lone SELECT, so stopping the server skips only the rows past the limit,
                        // which would otherwise all be read and discarded.
                        command.Cancel();
                        await CloseCancelledAsync(reader);
                        return new BatchResult(batch, resultSets, messages, recordsAffected, stopwatch.Elapsed);
                    }
                }
            }
            while (await reader.NextResultAsync(cancellationToken));

            recordsAffected = reader.RecordsAffected;
            await reader.CloseAsync();
        }
        catch (NpgsqlException ex)
        {
            // Statement errors arrive as PostgresException with a SQLSTATE; connection failures as their base class.
            messages.Add(ex is PostgresException statement
                ? ToMessage(statement, batch.Text)
                : new ServerMessage(ex.Message, 0, 20, 0));
        }
        finally
        {
            EndMessages();
        }

        return new BatchResult(batch, resultSets, messages, recordsAffected, stopwatch.Elapsed);
    }

    public async Task<long> StreamResultSetAsync(
        SqlBatch batch,
        int resultSetIndex,
        IRowSink sink,
        QueryOptions options,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(batch.Text, _connection) { CommandTimeout = options.CommandTimeoutSeconds };
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
        // Closing the reader reads every remaining row; cancelling the command stops the server instead.
        using var stopOnCancel = cancellationToken.Register(command.Cancel);
        var index = 0;
        do
        {
            if (reader.FieldCount == 0 || index++ < resultSetIndex) continue;

            sink.Begin(ReadColumns(reader));
            long count = 0;
            while (await reader.ReadAsync(cancellationToken))
            {
                sink.Row(await ReadRowAsync(reader, cancellationToken));
                count++;
            }

            return count;
        }
        while (await reader.NextResultAsync(cancellationToken));

        throw new InvalidOperationException($"The batch no longer returns result set {resultSetIndex + 1}.");
    }

    /// <summary>
    /// PostgreSQL ties a connection to its database, so a different database means a new physical connection.
    /// <see cref="NpgsqlConnection.CloneWithAsync"/> carries over the credentials and SSL callbacks this one was
    /// opened with, so only the database named in it changes.
    /// </summary>
    public async Task ChangeDatabaseAsync(string database, CancellationToken cancellationToken)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_connection.ConnectionString) { Database = database }.ConnectionString;
        var reopened = await _connection.CloneWithAsync(connectionString, cancellationToken);
        try
        {
            await reopened.OpenAsync(cancellationToken);
        }
        catch
        {
            await reopened.DisposeAsync();
            throw;
        }

        Subscribe(reopened);
        var previous = _connection;
        _connection = reopened;
        previous.Notice -= OnNotice;
        await previous.DisposeAsync();
    }

    public Task<IReadOnlyList<string>> GetDatabasesAsync(CancellationToken cancellationToken) =>
        QueryAsync(
            database: null,
            "SELECT datname FROM pg_catalog.pg_database WHERE datallowconn AND NOT datistemplate ORDER BY datname",
            r => r.GetString(0),
            cancellationToken);

    public Task<IReadOnlyList<DbObject>> GetObjectsAsync(string database, CancellationToken cancellationToken) =>
        QueryAsync(
            database,
            """
            SELECT n.nspname, c.relname,
                   CASE WHEN c.relkind IN ('v', 'm') THEN 'view' ELSE 'table' END
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f')
              AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
            UNION ALL
            SELECT DISTINCT n.nspname, p.proname,
                   CASE WHEN p.prokind = 'p' THEN 'procedure' ELSE 'function' END
            FROM pg_catalog.pg_proc p
            JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
            WHERE p.prokind IN ('f', 'p')
              AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
            ORDER BY 1, 2
            """,
            r => new DbObject(r.GetString(0), r.GetString(1), ToKind(r.GetString(2))),
            cancellationToken);

    public Task<IReadOnlyList<ColumnDefinition>> GetColumnsAsync(string database, DbObject table, CancellationToken cancellationToken) =>
        QueryAsync(
            database,
            """
            SELECT c.column_name,
                   c.data_type,
                   c.character_maximum_length,
                   c.numeric_precision,
                   c.numeric_scale,
                   c.datetime_precision,
                   c.udt_name,
                   c.is_nullable = 'YES' AS is_nullable,
                   c.is_identity = 'YES' OR COALESCE(c.column_default LIKE 'nextval(%', false) AS is_identity,
                   COALESCE(pk.is_key, false) AS is_primary_key
            FROM information_schema.columns c
            LEFT JOIN (
                SELECT a.attname AS column_name, true AS is_key
                FROM pg_catalog.pg_attribute a
                JOIN pg_catalog.pg_class cl ON cl.oid = a.attrelid
                JOIN pg_catalog.pg_namespace n ON n.oid = cl.relnamespace
                JOIN pg_catalog.pg_index i ON i.indrelid = cl.oid AND i.indisprimary
                WHERE n.nspname = @schema AND cl.relname = @name AND a.attnum = ANY (i.indkey)
            ) pk ON pk.column_name = c.column_name
            WHERE c.table_schema = @schema AND c.table_name = @name
            ORDER BY c.ordinal_position
            """,
            r => new ColumnDefinition(
                r.GetString(0),
                PostgresTypeFormatter.Format(TypeName(r), NullableInt(r, 2), NullableInt(r, 3) ?? NullableInt(r, 5), NullableInt(r, 4)),
                r.GetBoolean(7),
                r.GetBoolean(9),
                r.GetBoolean(8)),
            cancellationToken,
            ("@schema", table.Schema),
            ("@name", table.Name));

    /// <summary>PostgreSQL has no synonyms, so there is nothing to complete from.</summary>
    public Task<IReadOnlyList<DbObject>> GetSynonymsAsync(string database, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DbObject>>([]);

    public async Task<IReadOnlyList<ForeignKey>> GetForeignKeysAsync(string database, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(
            database,
            """
            SELECT ns.nspname, cl.relname, tns.nspname, tcl.relname, con.oid::bigint AS key_id,
                   fa.attname, ta.attname
            FROM pg_catalog.pg_constraint con
            JOIN pg_catalog.pg_class cl ON cl.oid = con.conrelid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = cl.relnamespace
            JOIN pg_catalog.pg_class tcl ON tcl.oid = con.confrelid
            JOIN pg_catalog.pg_namespace tns ON tns.oid = tcl.relnamespace
            CROSS JOIN LATERAL unnest(con.conkey) WITH ORDINALITY AS k(attnum, ord)
            JOIN pg_catalog.pg_attribute fa ON fa.attrelid = con.conrelid AND fa.attnum = k.attnum
            JOIN pg_catalog.pg_attribute ta ON ta.attrelid = con.confrelid AND ta.attnum = con.confkey[k.ord]
            WHERE con.contype = 'f'
              AND ns.nspname !~ '^pg_' AND ns.nspname <> 'information_schema'
            ORDER BY con.oid, k.ord
            """,
            r => (Key: r.GetInt64(4), FromSchema: r.GetString(0), FromTable: r.GetString(1), ToSchema: r.GetString(2),
                  ToTable: r.GetString(3), Column: new KeyColumn(r.GetString(5), r.GetString(6))),
            cancellationToken);
        return [.. rows.GroupBy(row => row.Key).Select(key =>
        {
            var first = key.First();
            return new ForeignKey(first.FromSchema, first.FromTable, first.ToSchema, first.ToTable, [.. key.Select(row => row.Column)]);
        })];
    }

    /// <summary>Reads a routine body from its own database, which is the one the connection is open on.</summary>
    public async Task<string> GetDefinitionAsync(DbObject routine, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(
            database: null,
            """
            SELECT pg_catalog.pg_get_functiondef(p.oid)
            FROM pg_catalog.pg_proc p
            JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = @schema AND p.proname = @name
            ORDER BY p.oid
            """,
            r => r.IsDBNull(0) ? string.Empty : r.GetString(0),
            cancellationToken,
            ("@schema", routine.Schema),
            ("@name", routine.Name));
        return rows.FirstOrDefault(text => text.Length > 0) ?? string.Empty;
    }

    public async Task<IReadOnlyList<SourceColumn>> DescribeResultAsync(string database, SqlBatch batch, CancellationToken cancellationToken)
    {
        var connection = _connection;
        NpgsqlConnection? other = null;
        try
        {
            if (!IsCurrent(database))
            {
                other = await OpenDatabaseAsync(database, cancellationToken);
                connection = other;
            }

            await using var command = new NpgsqlCommand(batch.Text, connection);
            // SchemaOnly compiles and describes the statements without running them; KeyInfo makes Npgsql look the
            // columns up in pg_catalog, which is where the table, column and key of SourceColumn come from.
            await using var reader = await command.ExecuteReaderAsync(
                CommandBehavior.SchemaOnly | CommandBehavior.KeyInfo, cancellationToken);
            do
            {
                if (reader.FieldCount == 0) continue;
                var columns = await reader.GetColumnSchemaAsync(cancellationToken);
                return [.. columns.Select(ToSourceColumn)];
            }
            while (await reader.NextResultAsync(cancellationToken));

            return [];
        }
        finally
        {
            if (other is not null) await other.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private static async Task<ResultSet> ReadResultSetAsync(NpgsqlDataReader reader, int maxRows, CancellationToken cancellationToken)
    {
        var columns = ReadColumns(reader);
        var rows = new List<object?[]>();
        var truncated = false;
        while (await reader.ReadAsync(cancellationToken))
        {
            if (maxRows > 0 && rows.Count == maxRows)
            {
                // Remaining rows are discarded by NextResultAsync; only the capped page is kept in memory.
                truncated = true;
                break;
            }

            rows.Add(await ReadRowAsync(reader, cancellationToken));
        }

        return new ResultSet(columns, rows, truncated);
    }

    /// <summary>Closing a reader whose command was cancelled reports the cancellation, which the caller asked for.</summary>
    private static async Task CloseCancelledAsync(NpgsqlDataReader reader)
    {
        try
        {
            await reader.CloseAsync();
        }
        catch (NpgsqlException)
        {
        }
    }

    private static ColumnInfo[] ReadColumns(NpgsqlDataReader reader)
    {
        var columns = new ColumnInfo[reader.FieldCount];
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] = new ColumnInfo(reader.GetName(i), reader.GetDataTypeName(i));
        }

        return columns;
    }

    private static async Task<object?[]> ReadRowAsync(NpgsqlDataReader reader, CancellationToken cancellationToken)
    {
        var row = new object?[reader.FieldCount];
        for (var i = 0; i < row.Length; i++)
        {
            row[i] = await reader.IsDBNullAsync(i, cancellationToken) ? null : reader.GetValue(i);
        }

        return row;
    }

    /// <summary>
    /// PostgreSQL has no browse-information mode, so the key columns a query leaves out are not added as hidden
    /// columns: a result that omits the key is simply not editable. Npgsql reports the origin and key of every column
    /// that does come from a table, which is what <see cref="ToSourceColumn"/> passes on.
    /// </summary>
    private static SourceColumn ToSourceColumn(NpgsqlDbColumn column) => new(
        column.ColumnName,
        IsHidden: false,
        column.BaseCatalogName,
        column.BaseSchemaName,
        column.BaseTableName,
        column.BaseColumnName,
        column.IsKey ?? false,
        column.IsReadOnly == false,
        PostgresTypeFormatter.Format(column.DataTypeName, column.ColumnSize, column.NumericPrecision, column.NumericScale));

    /// <summary>An array element and a user-defined type are named only in <c>udt_name</c>.</summary>
    private static string TypeName(NpgsqlDataReader reader) => reader.GetString(1) switch
    {
        "ARRAY" => reader.GetString(6).TrimStart('_') + "[]",
        "USER-DEFINED" => reader.GetString(6),
        var dataType => dataType,
    };

    private static int? NullableInt(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    private async Task<IReadOnlyList<T>> QueryAsync<T>(
        string? database,
        string sql,
        Func<NpgsqlDataReader, T> map,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        if (IsCurrent(database)) return await QueryOnAsync(_connection, sql, map, cancellationToken, parameters);

        // Another database's catalog can only be read over its own connection, and CurrentDatabase stays as it is.
        await using var other = await OpenDatabaseAsync(database!, cancellationToken);
        return await QueryOnAsync(other, sql, map, cancellationToken, parameters);
    }

    private static async Task<IReadOnlyList<T>> QueryOnAsync<T>(
        NpgsqlConnection connection,
        string sql,
        Func<NpgsqlDataReader, T> map,
        CancellationToken cancellationToken,
        IReadOnlyList<(string Name, object Value)> parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(map(reader));
        }

        return items;
    }

    private bool IsCurrent(string? database) =>
        string.IsNullOrEmpty(database) || string.Equals(database, CurrentDatabase, StringComparison.Ordinal);

    /// <summary>Opens a second, short-lived connection to <paramref name="database"/> with the same credentials.</summary>
    private async Task<NpgsqlConnection> OpenDatabaseAsync(string database, CancellationToken cancellationToken)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_connection.ConnectionString) { Database = database }.ConnectionString;
        var connection = await _connection.CloneWithAsync(connectionString, cancellationToken);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private void Subscribe(NpgsqlConnection connection) => connection.Notice += OnNotice;

    private void OnNotice(object sender, NpgsqlNoticeEventArgs e)
    {
        lock (_gate)
        {
            _messageSink?.Add(ToMessage(e.Notice, _messageText));
        }
    }

    private void BeginMessages(List<ServerMessage> messages, string text)
    {
        lock (_gate)
        {
            _messageSink = messages;
            _messageText = text;
        }
    }

    private void EndMessages()
    {
        lock (_gate)
        {
            _messageSink = null;
            _messageText = null;
        }
    }

    private static ServerMessage ToMessage(PostgresException exception, string text) =>
        new(
            exception.MessageText,
            NumberOf(exception.SqlState),
            SeverityOf(exception.InvariantSeverity, exception.Severity),
            LineOf(text, exception.BatchCommand?.CommandText, exception.Position));

    private static ServerMessage ToMessage(PostgresNotice notice, string? text) =>
        new(
            notice.MessageText,
            NumberOf(notice.SqlState),
            SeverityOf(notice.InvariantSeverity, notice.Severity),
            LineOf(text, null, notice.Position));

    /// <summary>
    /// PostgreSQL has no severity number like SQL Server's, so its levels are mapped onto the same scale:
    /// only ERROR and above exceed 10 and count as errors.
    /// </summary>
    private static byte SeverityOf(string invariantSeverity, string severity) =>
        (string.IsNullOrEmpty(invariantSeverity) ? severity : invariantSeverity).ToUpperInvariant() switch
        {
            "DEBUG" => 1,
            "LOG" => 2,
            "INFO" => 3,
            "NOTICE" => 4,
            "WARNING" => 10,
            "ERROR" => 16,
            "FATAL" => 20,
            "PANIC" => 22,
            var _ => 0,
        };

    /// <summary>
    /// PostgreSQL reports a SQLSTATE string, not a number: the two-character class (42 for syntax and access rule
    /// violations, 23 for integrity constraint violations) is the closest stable number.
    /// </summary>
    private static int NumberOf(string sqlState) =>
        sqlState.Length >= 2 && int.TryParse(sqlState[..2], out var number) ? number : 0;

    /// <summary>
    /// <paramref name="position"/> is 1-based and relative to the statement Npgsql sent, so the statement's own offset
    /// in the batch is added to report the line in the editor.
    /// </summary>
    private static int LineOf(string? text, string? statement, int position)
    {
        if (text is null || position <= 0) return 0;

        var offset = 0;
        if (!string.IsNullOrEmpty(statement))
        {
            var found = text.IndexOf(statement, StringComparison.Ordinal);
            if (found >= 0) offset = found;
        }

        var index = Math.Min(offset + position - 1, text.Length);
        var line = 1;
        for (var i = 0; i < index; i++)
        {
            if (text[i] == '\n') line++;
        }

        return line;
    }

    private static DbObjectKind ToKind(string kind) => kind switch
    {
        "table" => DbObjectKind.Table,
        "view" => DbObjectKind.View,
        "procedure" => DbObjectKind.Procedure,
        _ => DbObjectKind.Function,
    };
}
