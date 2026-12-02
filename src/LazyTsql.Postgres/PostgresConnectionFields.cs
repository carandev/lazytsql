using System.Data.Common;
using Npgsql;
using NpgsqlSslMode = Npgsql.SslMode;

namespace LazyTsql.Postgres;

/// <summary>SSL mode the login form offers; <see cref="Prefer"/> is Npgsql's own default.</summary>
public enum PostgresSslMode
{
    Disable,
    Allow,
    Prefer,
    Require,
    VerifyCA,
    VerifyFull,
}

/// <summary>The connection settings a login form edits, convertible to and from a keyword connection string.</summary>
public sealed record PostgresConnectionFields(
    string Host,
    string Database,
    string User,
    string Password,
    int Port = 5432,
    PostgresSslMode SslMode = PostgresSslMode.Prefer)
{
    private static readonly HashSet<string> EditableKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "host", "server",
        "port",
        "database", "db",
        "username", "user name", "userid", "user id", "uid",
        "password", "psw", "pwd",
        "sslmode", "ssl mode",
    };

    public string ToConnectionString()
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = Host.Trim(),
            Port = Port,
            SslMode = ToSslMode(SslMode),
        };
        if (!string.IsNullOrWhiteSpace(Database)) builder.Database = Database.Trim();
        if (!string.IsNullOrWhiteSpace(User)) builder.Username = User.Trim();
        if (!string.IsNullOrEmpty(Password)) builder.Password = Password;
        return builder.ConnectionString;
    }

    /// <summary>Returns null when the string has settings the form cannot represent, so editing it as fields would lose them.</summary>
    public static PostgresConnectionFields? TryParse(string connectionString)
    {
        // The form edits keyword strings only: rewriting a postgres:// URI as keywords would change how it is read.
        var trimmed = connectionString.TrimStart();
        if (trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            var raw = new DbConnectionStringBuilder { ConnectionString = connectionString };
            if (raw.Keys.Cast<string>().Any(key => !EditableKeys.Contains(key))) return null;
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            return null;
        }

        return new PostgresConnectionFields(
            builder.Host ?? string.Empty,
            builder.Database ?? string.Empty,
            builder.Username ?? string.Empty,
            builder.Password ?? string.Empty,
            builder.Port,
            FromSslMode(builder.SslMode));
    }

    private static NpgsqlSslMode ToSslMode(PostgresSslMode sslMode) => sslMode switch
    {
        PostgresSslMode.Disable => NpgsqlSslMode.Disable,
        PostgresSslMode.Allow => NpgsqlSslMode.Allow,
        PostgresSslMode.Prefer => NpgsqlSslMode.Prefer,
        PostgresSslMode.Require => NpgsqlSslMode.Require,
        PostgresSslMode.VerifyCA => NpgsqlSslMode.VerifyCA,
        PostgresSslMode.VerifyFull => NpgsqlSslMode.VerifyFull,
        _ => throw new ArgumentOutOfRangeException(nameof(sslMode), sslMode, "Unknown SSL mode."),
    };

    private static PostgresSslMode FromSslMode(NpgsqlSslMode sslMode) => sslMode switch
    {
        NpgsqlSslMode.Disable => PostgresSslMode.Disable,
        NpgsqlSslMode.Allow => PostgresSslMode.Allow,
        NpgsqlSslMode.Prefer => PostgresSslMode.Prefer,
        NpgsqlSslMode.Require => PostgresSslMode.Require,
        NpgsqlSslMode.VerifyCA => PostgresSslMode.VerifyCA,
        NpgsqlSslMode.VerifyFull => PostgresSslMode.VerifyFull,
        _ => throw new ArgumentOutOfRangeException(nameof(sslMode), sslMode, "Unknown SSL mode."),
    };
}
