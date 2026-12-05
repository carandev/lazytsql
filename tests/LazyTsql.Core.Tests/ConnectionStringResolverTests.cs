using LazyTsql.Core.Connections;
using LazyTsql.Core.Schema;

namespace LazyTsql.Core.Tests;

public class ConnectionStringResolverTests
{
    [Fact]
    public void Expands_environment_references()
    {
        var resolved = ConnectionStringResolver.Resolve(
            "Server=db;User Id=sa;Password=${DB_PASS};",
            name => name == "DB_PASS" ? "s3cret" : null);

        Assert.Equal("Server=db;User Id=sa;Password=s3cret;", resolved);
    }

    [Fact]
    public void Missing_variable_fails_with_its_name()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => ConnectionStringResolver.Resolve("Password=${MISSING}", _ => null));

        Assert.Contains("MISSING", error.Message);
    }

    [Fact]
    public void Connection_string_without_references_is_unchanged()
    {
        Assert.Equal("Server=db;", ConnectionStringResolver.Resolve("Server=db;", _ => null));
    }
}

public class SqlDialectTests
{
    [Fact]
    public void SqlServer_dialect_brackets_and_separates_batches()
    {
        var dialect = SqlDialect.For(DatabaseProvider.SqlServer);

        Assert.Same(SqlDialect.SqlServer, dialect);
        Assert.Equal(DatabaseProvider.SqlServer, dialect.Provider);
        Assert.Equal("dbo", dialect.DefaultSchema);
        Assert.True(dialect.HasBatchSeparator);
        Assert.Equal("[order]", dialect.QuoteIdentifier("order"));
    }

    [Fact]
    public void Postgres_dialect_double_quotes_and_has_no_batch_separator()
    {
        var dialect = SqlDialect.For(DatabaseProvider.Postgres);

        Assert.Same(SqlDialect.Postgres, dialect);
        Assert.Equal(DatabaseProvider.Postgres, dialect.Provider);
        Assert.Equal("public", dialect.DefaultSchema);
        Assert.False(dialect.HasBatchSeparator);
        Assert.Equal("\"order\"", dialect.QuoteIdentifier("order"));
    }

    [Theory]
    [InlineData(DatabaseProvider.SqlServer)]
    [InlineData(DatabaseProvider.Postgres)]
    public void For_covers_every_provider(DatabaseProvider provider) =>
        Assert.Equal(provider, SqlDialect.For(provider).Provider);

    [Fact]
    public void SqlServer_words_are_todays_keywords_and_types()
    {
        var dialect = SqlDialect.SqlServer;

        Assert.Contains("SELECT", dialect.Keywords);
        Assert.Contains("GO", dialect.Keywords);
        Assert.Contains("BIGINT", dialect.DataTypes);
        Assert.Contains("max", dialect.DataTypes);
        Assert.True(dialect.IsReservedWord("select"));
        Assert.True(dialect.IsReservedWord("NVARCHAR"));
        Assert.False(dialect.IsReservedWord("customers"));
        Assert.DoesNotContain("LIMIT", dialect.ReservedWords);
        Assert.DoesNotContain("JSONB", dialect.ReservedWords);
    }

    [Fact]
    public void Postgres_words_carry_its_own_keywords_and_types()
    {
        var dialect = SqlDialect.Postgres;

        foreach (var keyword in new[] { "LIMIT", "RETURNING", "ILIKE", "OFFSET", "SELECT" }) Assert.Contains(keyword, dialect.Keywords);
        foreach (var type in new[] { "SERIAL", "BIGSERIAL", "SMALLSERIAL", "TEXT", "TIMESTAMPTZ", "JSONB", "JSON", "UUID", "BYTEA", "BOOLEAN", "INET", "CIDR", "MACADDR", "INTERVAL", "NUMERIC", "REAL", "DOUBLE", "PRECISION" })
        {
            Assert.Contains(type, dialect.DataTypes);
        }

        Assert.Contains("ARRAY", dialect.ReservedWords);
        Assert.True(dialect.IsReservedWord("jsonb"));
        Assert.False(dialect.IsReservedWord("customers"));
    }

    [Fact]
    public void What_needs_no_quoting_differs_by_engine()
    {
        Assert.True(SqlDialect.SqlServer.IsRegularIdentifier("orders"));
        Assert.True(SqlDialect.SqlServer.IsRegularIdentifier("#temp"));
        Assert.True(SqlDialect.SqlServer.IsRegularIdentifier("a@b"));
        Assert.False(SqlDialect.SqlServer.IsRegularIdentifier("order details"));
        Assert.False(SqlDialect.SqlServer.IsRegularIdentifier("select"));

        Assert.True(SqlDialect.Postgres.IsRegularIdentifier("orders"));
        Assert.True(SqlDialect.Postgres.IsRegularIdentifier("_x$1"));
        Assert.False(SqlDialect.Postgres.IsRegularIdentifier("orders#1"));
        Assert.False(SqlDialect.Postgres.IsRegularIdentifier("order details"));
        Assert.False(SqlDialect.Postgres.IsRegularIdentifier("select"));
    }
}

public class ConnectionProfileProviderTests
{
    [Fact]
    public void Profile_defaults_to_sqlserver_so_existing_files_keep_working()
    {
        var profile = new ConnectionProfile("dev", "Server=db;");

        Assert.Equal(DatabaseProvider.SqlServer, profile.Provider);
        Assert.Same(SqlDialect.SqlServer, profile.Dialect);
    }

    [Fact]
    public void Profile_dialect_follows_its_provider()
    {
        var profile = new ConnectionProfile("pg", "Host=db;", Provider: DatabaseProvider.Postgres);

        Assert.Equal("public", profile.Dialect.DefaultSchema);
        Assert.Equal("\"users\"", profile.Dialect.QuoteIdentifier("users"));
    }
}

public class DbObjectQualifiedNameTests
{
    [Fact]
    public void Default_qualified_name_stays_sqlserver_bracketed()
    {
        var table = new DbObject("dbo", "users", DbObjectKind.Table);

        Assert.Equal("[dbo].[users]", table.QualifiedName);
        Assert.Equal("[dbo].[users]", table.QualifiedNameFor(SqlDialect.SqlServer));
    }

    [Fact]
    public void Qualified_name_quotes_with_the_given_dialect()
    {
        var table = new DbObject("public", "users", DbObjectKind.Table);

        Assert.Equal("\"public\".\"users\"", table.QualifiedNameFor(SqlDialect.Postgres));
    }
}
