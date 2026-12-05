using LazyTsql.Core;
using LazyTsql.Core.Batches;
using LazyTsql.Core.Editing;
using LazyTsql.Core.Execution;
using LazyTsql.Core.Schema;
using Npgsql;

namespace LazyTsql.Postgres.Tests;

/// <summary>Runs only when LAZYTSQL_TEST_POSTGRES_CONNECTION points at a disposable PostgreSQL.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public static string? ConnectionString => Environment.GetEnvironmentVariable("LAZYTSQL_TEST_POSTGRES_CONNECTION");

    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(ConnectionString)) Skip = "LAZYTSQL_TEST_POSTGRES_CONNECTION is not set.";
    }
}

/// <summary>A theory that runs only when LAZYTSQL_TEST_POSTGRES_CONNECTION points at a disposable PostgreSQL.</summary>
public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (string.IsNullOrEmpty(PostgresFactAttribute.ConnectionString)) Skip = "LAZYTSQL_TEST_POSTGRES_CONNECTION is not set.";
    }
}

public class PostgresSessionTests
{
    private static Task<IDatabaseSession> OpenAsync() =>
        new PostgresConnector().OpenAsync(PostgresFactAttribute.ConnectionString!, CancellationToken.None);

    private static Task<BatchResult> RunAsync(IDatabaseSession session, string sql, int maxRows = 1000) =>
        session.ExecuteAsync(new SqlBatch(sql, 1), new QueryOptions(maxRows), CancellationToken.None);

    /// <summary>The database the connection string opens, which a test returns to before dropping another one.</summary>
    private static string HomeDatabase =>
        new NpgsqlConnectionStringBuilder(PostgresFactAttribute.ConnectionString!).Database ?? "postgres";

    private static string Quote(string identifier) => SqlDialect.Postgres.QuoteIdentifier(identifier);

    private static async Task<string> CreateDatabaseAsync(IDatabaseSession session)
    {
        var database = $"lazytsql_{Guid.NewGuid():N}";
        await RunAsync(session, $"CREATE DATABASE {Quote(database)}");
        return database;
    }

    private static async Task DropDatabaseAsync(IDatabaseSession session, string database)
    {
        await session.ChangeDatabaseAsync(HomeDatabase, CancellationToken.None);
        // Idle pooled connections to the scratch database would make a plain DROP fail; WITH (FORCE) also ends any active ones.
        NpgsqlConnection.ClearAllPools();
        var result = await RunAsync(session, $"DROP DATABASE {Quote(database)} WITH (FORCE)");
        var errors = result.Messages.Where(m => m.IsError).Select(m => m.Text).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException($"Failed to drop scratch database '{database}': {string.Join("; ", errors)}");
    }

    [PostgresFact]
    public async Task Returns_every_result_set_with_columns_and_nulls()
    {
        await using var session = await OpenAsync();

        var result = await RunAsync(session, "SELECT 1 AS id, 'a'::text AS name; SELECT NULL::integer AS empty;");

        Assert.Equal(2, result.ResultSets.Count);
        Assert.Equal(["id", "name"], result.ResultSets[0].Columns.Select(c => c.Name));
        Assert.Equal([1, "a"], result.ResultSets[0].Rows[0]);
        Assert.Null(result.ResultSets[1].Rows[0][0]);
        Assert.False(result.HasErrors);
    }

    [PostgresFact]
    public async Task Caps_rows_and_keeps_reading_later_result_sets()
    {
        await using var session = await OpenAsync();

        var result = await RunAsync(session, "SELECT generate_series(1, 50) AS id; SELECT 2 AS second;", maxRows: 10);

        Assert.Equal(10, result.ResultSets[0].Rows.Count);
        Assert.True(result.ResultSets[0].IsTruncated);
        Assert.Equal(2, result.ResultSets[1].Rows[0][0]);
    }

    [PostgresTheory]
    [InlineData(5)]
    [InlineData(1000)]
    public async Task Caps_rows_at_the_configured_limit(int maxRows)
    {
        await using var session = await OpenAsync();

        var result = await RunAsync(session, "SELECT generate_series(1, 1500) AS id", maxRows);

        Assert.Equal(maxRows, result.ResultSets[0].Rows.Count);
        Assert.True(result.ResultSets[0].IsTruncated);
    }

    [PostgresFact]
    public async Task Collects_notices_and_errors_with_line_numbers()
    {
        await using var session = await OpenAsync();

        var info = await RunAsync(session, "DO $$ BEGIN RAISE NOTICE 'hello from postgres'; END $$;");
        var error = await RunAsync(session, "SELECT 1\nFROM\nmissing_table;");

        Assert.Equal("hello from postgres", Assert.Single(info.Messages).Text);
        Assert.False(info.HasErrors);
        var failure = Assert.Single(error.Messages, m => m.IsError);
        // 42P01: undefined_table, so the SQLSTATE class is 42; the position points at line 3.
        Assert.Equal(42, failure.Number);
        Assert.Equal(3, failure.LineNumber);
        Assert.Empty(error.ResultSets);
    }

    [PostgresFact]
    public async Task Exposes_the_database_named_in_the_connection_string()
    {
        var raw = PostgresFactAttribute.ConnectionString!;
        var withDatabase = new NpgsqlConnectionStringBuilder(raw) { Database = "postgres" }.ConnectionString;
        var withoutDatabase = new NpgsqlConnectionStringBuilder(raw) { Database = null }.ConnectionString;
        await using var scoped = await new PostgresConnector().OpenAsync(withDatabase, CancellationToken.None);
        await using var unscoped = await new PostgresConnector().OpenAsync(withoutDatabase, CancellationToken.None);

        Assert.Equal("postgres", scoped.ConfiguredDatabase);
        Assert.Null(unscoped.ConfiguredDatabase);
    }

    [PostgresFact]
    public async Task Reports_records_affected()
    {
        await using var session = await OpenAsync();
        await RunAsync(session, "CREATE TEMP TABLE batch_rows (id integer)");

        var result = await RunAsync(session, "INSERT INTO batch_rows VALUES (1), (2), (3)");

        Assert.Equal(3, result.RecordsAffected);
    }

    [PostgresFact]
    public async Task Introspects_tables_views_routines_columns_and_definitions()
    {
        await using var session = await OpenAsync();
        var database = await CreateDatabaseAsync(session);
        try
        {
            await session.ChangeDatabaseAsync(database, CancellationToken.None);
            await RunAsync(session, """
                CREATE TABLE public.customers (
                    id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    name varchar(100) NULL,
                    balance numeric(10,2) NOT NULL);
                CREATE VIEW public.rich_customers AS SELECT id, name FROM public.customers;
                CREATE FUNCTION public.get_customers() RETURNS SETOF public.customers
                    LANGUAGE sql AS $$ SELECT * FROM public.customers $$;
                CREATE PROCEDURE public.reset_customers() LANGUAGE sql AS $$ DELETE FROM public.customers $$;
                """);

            var databases = await session.GetDatabasesAsync(CancellationToken.None);
            var objects = await session.GetObjectsAsync(database, CancellationToken.None);
            var table = Assert.Single(objects, o => o.Kind == DbObjectKind.Table);
            var view = Assert.Single(objects, o => o.Kind == DbObjectKind.View);
            var function = Assert.Single(objects, o => o.Kind == DbObjectKind.Function);
            var procedure = Assert.Single(objects, o => o.Kind == DbObjectKind.Procedure);
            var columns = await session.GetColumnsAsync(database, table, CancellationToken.None);
            var functionDefinition = await session.GetDefinitionAsync(function, CancellationToken.None);
            var procedureDefinition = await session.GetDefinitionAsync(procedure, CancellationToken.None);
            var synonyms = await session.GetSynonymsAsync(database, CancellationToken.None);

            Assert.Contains(database, databases);
            Assert.Equal(database, session.CurrentDatabase);
            Assert.Equal(new DbObject("public", "customers", DbObjectKind.Table), table);
            Assert.Equal(new DbObject("public", "rich_customers", DbObjectKind.View), view);
            Assert.Equal(new DbObject("public", "get_customers", DbObjectKind.Function), function);
            Assert.Equal(new DbObject("public", "reset_customers", DbObjectKind.Procedure), procedure);
            Assert.Equal(
            [
                new ColumnDefinition("id", "integer", false, true, true),
                new ColumnDefinition("name", "varchar(100)", true, false, false),
                new ColumnDefinition("balance", "numeric(10,2)", false, false, false),
            ], columns);
            Assert.Contains("CREATE OR REPLACE FUNCTION public.get_customers", functionDefinition);
            Assert.Contains("CREATE OR REPLACE PROCEDURE public.reset_customers", procedureDefinition);
            Assert.Empty(synonyms);
        }
        finally
        {
            await DropDatabaseAsync(session, database);
        }
    }

    [PostgresFact]
    public async Task Reads_another_database_without_changing_the_current_one()
    {
        await using var session = await OpenAsync();
        var current = session.CurrentDatabase;
        var other = await CreateDatabaseAsync(session);
        try
        {
            await session.ChangeDatabaseAsync(other, CancellationToken.None);
            await RunAsync(session, "CREATE TABLE public.items (id integer NOT NULL PRIMARY KEY)");
            await session.ChangeDatabaseAsync(current, CancellationToken.None);

            var objects = await session.GetObjectsAsync(other, CancellationToken.None);
            var table = Assert.Single(objects);
            var columns = await session.GetColumnsAsync(other, table, CancellationToken.None);

            Assert.Equal(new DbObject("public", "items", DbObjectKind.Table), table);
            Assert.Equal("id", Assert.Single(columns).Name);
            Assert.Equal(current, session.CurrentDatabase);
        }
        finally
        {
            await DropDatabaseAsync(session, other);
        }
    }

    [PostgresFact]
    public async Task Reads_foreign_keys_of_another_database()
    {
        await using var session = await OpenAsync();
        var current = session.CurrentDatabase;
        var other = await CreateDatabaseAsync(session);
        try
        {
            await session.ChangeDatabaseAsync(other, CancellationToken.None);
            await RunAsync(session, """
                CREATE TABLE public.lines (order_id integer NOT NULL, line integer NOT NULL, PRIMARY KEY (order_id, line));
                CREATE TABLE public.shipments (id integer NOT NULL, line integer NOT NULL, order_id integer NOT NULL,
                    FOREIGN KEY (order_id, line) REFERENCES public.lines (order_id, line));
                """);
            await session.ChangeDatabaseAsync(current, CancellationToken.None);

            var key = Assert.Single(await session.GetForeignKeysAsync(other, CancellationToken.None));

            Assert.Equal(("public", "shipments", "public", "lines"), (key.FromSchema, key.FromTable, key.ToSchema, key.ToTable));
            Assert.Equal([new KeyColumn("order_id", "order_id"), new KeyColumn("line", "line")], key.Columns);
            Assert.Equal(current, session.CurrentDatabase);
        }
        finally
        {
            await DropDatabaseAsync(session, other);
        }
    }

    [PostgresFact]
    public async Task Change_database_reopens_the_connection_against_the_new_database()
    {
        await using var session = await OpenAsync();
        var other = await CreateDatabaseAsync(session);
        try
        {
            await session.ChangeDatabaseAsync(other, CancellationToken.None);

            var result = await RunAsync(session, "SELECT current_database()");

            Assert.Equal(other, session.CurrentDatabase);
            Assert.Equal(other, result.ResultSets[0].Rows[0][0]);
        }
        finally
        {
            await DropDatabaseAsync(session, other);
        }
    }

    [PostgresFact]
    public async Task Describes_columns_for_inline_editing_without_running_the_query()
    {
        await using var session = await OpenAsync();
        var database = await CreateDatabaseAsync(session);
        try
        {
            await session.ChangeDatabaseAsync(database, CancellationToken.None);
            await RunAsync(session, "CREATE TABLE public.customers (id integer PRIMARY KEY, name varchar(100) NULL)");

            var described = await session.DescribeResultAsync(
                database, new SqlBatch("SELECT id, name FROM public.customers", 1), CancellationToken.None);
            // Describing a query that cannot run (division by zero) proves it is compiled, not executed.
            var computed = await session.DescribeResultAsync(
                database, new SqlBatch("SELECT 1 / 0 AS boom", 1), CancellationToken.None);

            Assert.Equal(
            [
                new SourceColumn("id", false, database, "public", "customers", "id", true, true, "integer"),
                new SourceColumn("name", false, database, "public", "customers", "name", false, true, "varchar(100)"),
            ], described);
            var boom = Assert.Single(computed);
            Assert.Equal("boom", boom.Name);
            Assert.Null(boom.Table);
            Assert.False(boom.IsUpdatable);
            Assert.False(boom.IsKey);
            Assert.Equal("integer", boom.TypeName);
        }
        finally
        {
            await DropDatabaseAsync(session, database);
        }
    }

    [PostgresFact]
    public async Task Max_rows_zero_returns_every_row()
    {
        await using var session = await OpenAsync();

        var result = await RunAsync(session, "SELECT generate_series(1, 1500) AS id", maxRows: 0);

        Assert.Equal(1500, result.ResultSets[0].Rows.Count);
        Assert.False(result.ResultSets[0].IsTruncated);
    }

    [PostgresFact]
    public async Task Streams_every_row_of_the_chosen_result_set()
    {
        await using var session = await OpenAsync();
        var sink = new RecordingSink();
        var batch = new SqlBatch("SELECT 1 AS first; SELECT generate_series(1, 1500) AS id;", 1);

        var count = await session.StreamResultSetAsync(batch, 1, sink, new QueryOptions(), CancellationToken.None);

        Assert.Equal(1500, count);
        Assert.Equal(["id"], sink.Columns.Select(c => c.Name));
        Assert.Equal(1500, sink.Rows.Count);
    }

    [PostgresFact]
    public async Task Streaming_a_missing_result_set_fails()
    {
        await using var session = await OpenAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.StreamResultSetAsync(new SqlBatch("SELECT 1", 1), 1, new RecordingSink(), new QueryOptions(), CancellationToken.None));
    }

    [PostgresFact]
    public async Task A_lone_SELECT_stops_the_server_at_the_row_limit_instead_of_reading_the_rest()
    {
        await using var session = await OpenAsync();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Billions of rows: reading past the limit would not finish.
        var result = await RunAsync(
            session,
            "SELECT a, b FROM generate_series(1, 1000000) a, generate_series(1, 1000000) b",
            maxRows: 10);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
        Assert.Equal(10, result.ResultSets[0].Rows.Count);
        Assert.True(result.ResultSets[0].IsTruncated);
        Assert.Empty(result.Messages);
        Assert.Equal(1, (await RunAsync(session, "SELECT 1 AS still_usable")).ResultSets[0].Rows[0][0]);
    }

    private sealed class RecordingSink : IRowSink
    {
        public IReadOnlyList<ColumnInfo> Columns { get; private set; } = [];
        public List<object?[]> Rows { get; } = [];
        public void Begin(IReadOnlyList<ColumnInfo> columns) => Columns = columns;
        public int Count { get; private set; }
        public void Row(object?[] values)
        {
            // Only counts: a huge stream must not be held in memory.
            if (Count++ < 2000) Rows.Add(values);
        }
    }
}
