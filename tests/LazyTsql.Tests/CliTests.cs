using System.Text;
using System.Text.Json;
using LazyTsql.Cli;
using LazyTsql.Core;
using LazyTsql.Core.Batches;
using LazyTsql.Core.Connections;
using LazyTsql.Core.Execution;
using LazyTsql.Infrastructure;
using LazyTsql.Output;

namespace LazyTsql.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("lazytsql-tests-").FullName;

    private FileConnectionStore Store => new(Path.Combine(_directory, "connections.json"));

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Parses_command_options_flags_and_positionals()
    {
        var args = CliArguments.Parse(["schema", "-c", "dev", "dbo.users", "--json", "--max-rows", "5"]);

        Assert.Equal("schema", args.Command);
        Assert.Equal("dev", args.Get("-c", "--connection"));
        Assert.Equal(["dbo.users"], args.Positionals);
        Assert.True(args.Has("--json"));
        Assert.Equal(5, args.GetInt("-m", "--max-rows", 1000));
    }

    [Fact]
    public void Option_without_value_and_invalid_number_are_usage_errors()
    {
        Assert.Throws<CliException>(() => CliArguments.Parse(["query", "-q"]));
        Assert.Throws<CliException>(() => CliArguments.Parse(["query", "--max-rows", "0"]).GetInt("-m", "--max-rows", 1));
    }

    [Fact]
    public void Display_name_never_includes_the_raw_connection_string()
    {
        var store = Store;
        store.Upsert(new ConnectionProfile("dev", "Server=db;Password=saved"));

        Assert.Equal("dev", ConnectionResolver.DisplayName("DEV", store));
        Assert.Equal("localhost,14339/shop", ConnectionResolver.DisplayName("Server=localhost,14339;Database=shop;User Id=sa;Password=s3cret!", store));
        Assert.Equal("tcp:host", ConnectionResolver.DisplayName("Data Source=tcp:host;Pwd=s3cret!", store));
        Assert.Equal("connection string", ConnectionResolver.DisplayName("Password=s3cret!;=broken", store));
        Assert.Equal(ConnectionResolver.EnvironmentVariable, ConnectionResolver.DisplayName(null, store));
    }

    [Fact]
    public void Display_name_reads_postgres_host_port_and_database()
    {
        var store = Store;

        Assert.Equal("dbhost:5432/shop", ConnectionResolver.DisplayName("Host=dbhost;Port=5432;Database=shop;Username=app;Password=s3cret!", store));
        Assert.Equal("dbhost/shop", ConnectionResolver.DisplayName("Host=dbhost;Database=shop;Password=s3cret!", store));
        Assert.Equal("dbhost", ConnectionResolver.DisplayName("Host=dbhost;Password=s3cret!", store));
        Assert.Equal("connection string", ConnectionResolver.DisplayName("postgres://app:s3cret!@dbhost:5432/shop", store));
    }

    [Fact]
    public void Resolver_accepts_postgres_uris_as_raw_connection_strings()
    {
        Func<string, string?> env = _ => null;

        Assert.Equal("postgres://app:s3cret!@dbhost:5432/shop", ConnectionResolver.Resolve("postgres://app:s3cret!@dbhost:5432/shop", Store, env));
        Assert.Equal("postgresql://app@dbhost/shop", ConnectionResolver.Resolve("postgresql://app@dbhost/shop", Store, env));
    }

    [Fact]
    public void Provider_option_selects_the_database_provider()
    {
        Assert.Equal(DatabaseProvider.Postgres, CliArguments.Parse(["schema", "--provider", "postgres", "public.users"]).GetProvider("--provider"));
        Assert.Equal(DatabaseProvider.Postgres, CliArguments.Parse(["schema", "--provider", "POSTGRES"]).GetProvider("--provider"));
        Assert.Equal(DatabaseProvider.SqlServer, CliArguments.Parse(["schema", "--provider", "sqlserver"]).GetProvider("--provider"));
        Assert.Equal(DatabaseProvider.SqlServer, CliArguments.Parse(["schema", "public.users"]).GetProvider("--provider"));
        Assert.Equal(DatabaseProvider.Postgres, CliArguments.Parse(["schema"]).GetProvider("--provider", DatabaseProvider.Postgres));
        var error = Assert.Throws<CliException>(() => CliArguments.Parse(["schema", "--provider", "mysql"]).GetProvider("--provider"));
        Assert.Contains("mysql", error.Message);
    }

    [Fact]
    public void Store_round_trips_the_provider_and_defaults_missing_ones_to_sqlserver()
    {
        Store.Upsert(new ConnectionProfile("pg", "Host=dbhost;Database=shop;", Provider: DatabaseProvider.Postgres));
        Store.Upsert(new ConnectionProfile("legacy", "Server=db;"));

        var loaded = Store.Load().ToDictionary(p => p.Name);
        Assert.Equal(DatabaseProvider.Postgres, loaded["pg"].Provider);
        Assert.Equal(DatabaseProvider.SqlServer, loaded["legacy"].Provider);

        // A file written before the computed dialect was kept out of the store still loads.
        File.WriteAllText(Store.Path, """
            [
              { "name": "older", "connectionString": "Server=db;", "dialect": { "provider": 1 } }
            ]
            """);

        var deserialized = Assert.Single(Store.Load());
        Assert.Equal("older", deserialized.Name);
        Assert.Equal(DatabaseProvider.SqlServer, deserialized.Provider);
        Assert.Equal(DatabaseProvider.SqlServer, deserialized.Dialect.Provider);
    }

    [Fact]
    public void Saved_profile_file_holds_no_computed_dialect()
    {
        Store.Upsert(new ConnectionProfile("pg", "Host=dbhost;Database=shop;", Provider: DatabaseProvider.Postgres));

        var json = File.ReadAllText(Store.Path);
        Assert.DoesNotContain("\"dialect\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.True(json.Length < 500, json);

        var loaded = Assert.Single(Store.Load());
        Assert.Equal(DatabaseProvider.Postgres, loaded.Provider);
        Assert.Equal(DatabaseProvider.Postgres, loaded.Dialect.Provider);
    }

    [Fact]
    public void Store_round_trips_profiles_with_owner_only_permissions()
    {
        Store.Upsert(new ConnectionProfile("dev", "Server=a;"));
        Store.Upsert(new ConnectionProfile("DEV", "Server=b;"));
        Store.Upsert(new ConnectionProfile("app", "Server=c;"));

        Assert.Equal([new ConnectionProfile("app", "Server=c;"), new ConnectionProfile("DEV", "Server=b;")], Store.Load());
        Assert.True(Store.Remove("dev"));
        Assert.False(Store.Remove("dev"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Store.Path));
        }
    }

    [Fact]
    public void Upsert_replacing_an_old_name_renames_the_profile()
    {
        Store.Upsert(new ConnectionProfile("dev", "Server=a;"));
        Store.Upsert(new ConnectionProfile("prod", "Server=p;"));

        Store.Upsert(new ConnectionProfile("local", "Server=b;"), replacing: "dev");

        Assert.Equal([new ConnectionProfile("local", "Server=b;"), new ConnectionProfile("prod", "Server=p;")], Store.Load());
    }

    [Fact]
    public void Resolver_prefers_saved_profile_then_raw_string_then_environment()
    {
        Store.Upsert(new ConnectionProfile("dev", "Server=db;Password=${PASS};"));
        Func<string, string?> env = name => name switch
        {
            "PASS" => "x",
            ConnectionResolver.EnvironmentVariable => "Server=fromenv;",
            _ => null,
        };

        Assert.Equal("Server=db;Password=x;", ConnectionResolver.Resolve("dev", Store, env));
        Assert.Equal("Server=raw;", ConnectionResolver.Resolve("Server=raw;", Store, env));
        Assert.Equal("Server=fromenv;", ConnectionResolver.Resolve(null, Store, env));
        Assert.Throws<CliException>(() => ConnectionResolver.Resolve("unknown", Store, env));
        Assert.Throws<CliException>(() => ConnectionResolver.Resolve(null, Store, _ => null));
    }

    [Fact]
    public void Provider_resolution_follows_the_uri_then_the_profile_then_the_option()
    {
        Store.Upsert(new ConnectionProfile("pg", "Host=dbhost;Database=shop;", Provider: DatabaseProvider.Postgres));
        Store.Upsert(new ConnectionProfile("mssql", "Server=db;"));
        Func<string, string?> env = _ => null;

        Assert.Equal(DatabaseProvider.Postgres, ConnectionResolver.ResolveProvider("postgres://app@dbhost/shop", Store, env));
        Assert.Equal(DatabaseProvider.Postgres, ConnectionResolver.ResolveProvider("PostgreSql://app@dbhost/shop", Store, env));
        Assert.Equal(DatabaseProvider.Postgres, ConnectionResolver.ResolveProvider("PG", Store, env));
        Assert.Equal(DatabaseProvider.SqlServer, ConnectionResolver.ResolveProvider("mssql", Store, env));
        // A saved profile decides, even against --provider.
        Assert.Equal(DatabaseProvider.SqlServer, ConnectionResolver.ResolveProvider("mssql", Store, env, DatabaseProvider.Postgres));
        // A raw keyword string has no provider of its own: only --provider names it.
        Assert.Equal(DatabaseProvider.SqlServer, ConnectionResolver.ResolveProvider("Host=dbhost;Database=shop;", Store, env));
        Assert.Equal(DatabaseProvider.Postgres, ConnectionResolver.ResolveProvider("Host=dbhost;Database=shop;", Store, env, DatabaseProvider.Postgres));
    }

    [Fact]
    public void Provider_resolution_falls_back_to_the_environment_connection()
    {
        Func<string, string?> env = name => name == ConnectionResolver.EnvironmentVariable ? "postgres://app@dbhost/shop" : null;

        Assert.Equal(DatabaseProvider.Postgres, ConnectionResolver.ResolveProvider(null, Store, env));
        Assert.Equal(DatabaseProvider.SqlServer, ConnectionResolver.ResolveProvider(null, Store, _ => null));
        Assert.Equal(DatabaseProvider.Postgres, ConnectionResolver.ResolveProvider(null, Store, _ => null, DatabaseProvider.Postgres));
    }

    [Fact]
    public void A_postgres_uri_becomes_the_keyword_string_the_driver_reads()
    {
        var normalized = ConnectionResolver.ForOpen("postgres://app:s3cret!@dbhost:5433/shop?sslmode=require", DatabaseProvider.Postgres);

        var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = normalized };
        Assert.Equal("dbhost", builder["Host"]);
        Assert.Equal("5433", builder["Port"]);
        Assert.Equal("shop", builder["Database"]);
        Assert.Equal("app", builder["Username"]);
        Assert.Equal("s3cret!", builder["Password"]);
        Assert.Equal("require", builder["SSL Mode"]);
        // Anything else is handed over unchanged.
        Assert.Equal("Server=db1;", ConnectionResolver.ForOpen("Server=db1;", DatabaseProvider.SqlServer));
        Assert.Equal("Host=dbhost;", ConnectionResolver.ForOpen("Host=dbhost;", DatabaseProvider.Postgres));
    }

    [Fact]
    public void Json_output_keeps_types_and_maps_message_lines_to_the_script()
    {
        var resultSet = new ResultSet(
            [new ColumnInfo("id", "int"), new ColumnInfo("price", "decimal"), new ColumnInfo("note", "nvarchar")],
            [[1, 12.50m, null]],
            IsTruncated: true);
        var batch = new BatchResult(new SqlBatch("SELECT ...", StartLine: 4), [resultSet], [new ServerMessage("boom", 208, 16, 2)], -1, TimeSpan.Zero);

        using var stream = new MemoryStream();
        JsonResultWriter.WriteBatches(stream, [batch]);
        using var document = JsonDocument.Parse(stream.ToArray());
        var root = document.RootElement;

        Assert.False(root.GetProperty("success").GetBoolean());
        var output = root.GetProperty("batches")[0];
        Assert.Equal(5, output.GetProperty("messages")[0].GetProperty("line").GetInt32());
        Assert.Equal("error", output.GetProperty("messages")[0].GetProperty("level").GetString());
        var row = output.GetProperty("resultSets")[0].GetProperty("rows")[0];
        Assert.Equal(JsonValueKind.Number, row[0].ValueKind);
        Assert.Equal("12.50", row[1].GetRawText());
        Assert.Equal(JsonValueKind.Null, row[2].ValueKind);
        Assert.True(output.GetProperty("resultSets")[0].GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public void Text_output_aligns_columns_and_shows_null()
    {
        var resultSet = new ResultSet([new ColumnInfo("id", "int"), new ColumnInfo("name", "nvarchar")], [[1, "Ana"], [22, null]], false);
        var output = new StringWriter();

        TextResultWriter.WriteTable(output, resultSet);

        Assert.Equal(
            "id | name\n---+-----\n1  | Ana\n22 | NULL\n(2 rows)\n\n",
            output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Value_formatter_is_culture_invariant()
    {
        Assert.Equal("1.5", ValueFormatter.Format(1.5m));
        Assert.Equal("0xCAFE", ValueFormatter.Format(new byte[] { 0xCA, 0xFE }));
        Assert.Equal("2026-01-02", ValueFormatter.Format(new DateTime(2026, 1, 2)));
        Assert.Equal("a⏎b", ValueFormatter.FormatSingleLine("a\nb"));
    }
}
