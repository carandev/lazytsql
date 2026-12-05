using Npgsql;

namespace LazyTsql.Postgres.Tests;

public class PostgresConnectionFieldsTests
{
    [Fact]
    public void Builds_a_keyword_connection_string_with_every_field()
    {
        var fields = new PostgresConnectionFields("db.local", "shop", "app", "${DB_PASS}", Port: 5433, PostgresSslMode.VerifyFull);

        var builder = new NpgsqlConnectionStringBuilder(fields.ToConnectionString());

        Assert.Equal("db.local", builder.Host);
        Assert.Equal(5433, builder.Port);
        Assert.Equal("shop", builder.Database);
        Assert.Equal("app", builder.Username);
        Assert.Equal("${DB_PASS}", builder.Password);
        Assert.Equal(SslMode.VerifyFull, builder.SslMode);
    }

    [Fact]
    public void Omits_empty_values_and_keeps_the_documented_defaults()
    {
        var fields = new PostgresConnectionFields("db.local", "", "", "");

        var builder = new NpgsqlConnectionStringBuilder(fields.ToConnectionString());

        Assert.Equal("db.local", builder.Host);
        Assert.Null(builder.Database);
        Assert.Null(builder.Username);
        Assert.Null(builder.Password);
        Assert.Equal(5432, builder.Port);
        Assert.Equal(SslMode.Prefer, builder.SslMode);
    }

    [Fact]
    public void Parses_back_what_it_builds()
    {
        var original = new PostgresConnectionFields("db.local", "shop", "app", "p;w=d", Port: 5433, PostgresSslMode.Require);

        Assert.Equal(original, PostgresConnectionFields.TryParse(original.ToConnectionString()));
    }

    [Fact]
    public void Parses_common_aliases()
    {
        var fields = PostgresConnectionFields.TryParse(
            "Server=db.local;Port=5433;DB=app;User Id=app;PWD=x;SSL Mode=Disable");

        Assert.Equal(new PostgresConnectionFields("db.local", "app", "app", "x", Port: 5433, PostgresSslMode.Disable), fields);
    }

    [Fact]
    public void Connection_strings_with_other_settings_cannot_be_edited_as_fields()
    {
        Assert.Null(PostgresConnectionFields.TryParse("Host=db.local;Username=app;Pooling=false"));
        Assert.Null(PostgresConnectionFields.TryParse("Host=db.local;Command Timeout=5"));
        Assert.Null(PostgresConnectionFields.TryParse("not a connection string"));
    }

    [Fact]
    public void Postgres_uris_cannot_be_edited_as_fields()
    {
        // The form edits keyword strings; rewriting a URI as keywords would change how it is read.
        Assert.Null(PostgresConnectionFields.TryParse("postgres://app:secret@db.local:5432/shop"));
        Assert.Null(PostgresConnectionFields.TryParse("postgresql://db.local/shop"));
    }
}
