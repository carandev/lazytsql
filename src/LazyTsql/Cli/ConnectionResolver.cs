using System.Data.Common;
using LazyTsql.Core;
using LazyTsql.Core.Connections;
using LazyTsql.Infrastructure;

namespace LazyTsql.Cli;

public static class ConnectionResolver
{
    public const string EnvironmentVariable = "LAZYTSQL_CONNECTION";

    /// <summary>
    /// Resolves <c>-c</c>: a saved profile name, otherwise a raw connection string,
    /// falling back to <c>LAZYTSQL_CONNECTION</c> when the option is absent.
    /// </summary>
    public static string Resolve(string? option, FileConnectionStore store, Func<string, string?> getEnvironmentVariable)
    {
        var value = option ?? getEnvironmentVariable(EnvironmentVariable)
            ?? throw new CliException($"No connection given. Use -c <name|connection string> or set {EnvironmentVariable}.");

        var profile = store.Load().FirstOrDefault(p => p.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
        var connectionString = profile?.ConnectionString
            ?? (IsRawConnectionString(value) ? value : throw new CliException($"Unknown connection '{value}'. Run 'lazytsql connections list'."));

        return ConnectionStringResolver.Resolve(connectionString, getEnvironmentVariable);
    }

    /// <summary>A raw connection string is a keyword string or a <c>postgres://</c> / <c>postgresql://</c> URI.</summary>
    private static bool IsRawConnectionString(string value) =>
        value.Contains('=')
        || IsPostgresUri(value);

    /// <summary>Whether the value is a URI-shaped PostgreSQL connection string.</summary>
    internal static bool IsPostgresUri(string value) =>
        value.TrimStart().StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
        || value.TrimStart().StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Which engine <c>-c</c> connects to, decided the way the connection itself names it: a <c>postgres://</c> or
    /// <c>postgresql://</c> URI is PostgreSQL, then a saved profile keeps the provider it was saved with, and only then
    /// does <paramref name="provider"/> (from <c>--provider</c>) decide, with SQL Server when that is absent too.
    /// </summary>
    public static DatabaseProvider ResolveProvider(
        string? option,
        FileConnectionStore store,
        Func<string, string?> getEnvironmentVariable,
        DatabaseProvider? provider = null)
    {
        var value = option ?? getEnvironmentVariable(EnvironmentVariable);
        if (value is null) return provider ?? DatabaseProvider.SqlServer;
        if (IsPostgresUri(value)) return DatabaseProvider.Postgres;
        if (store.Load().FirstOrDefault(p => p.Name.Equals(value, StringComparison.OrdinalIgnoreCase)) is { } profile) return profile.Provider;
        return provider ?? DatabaseProvider.SqlServer;
    }

    /// <summary>
    /// The string to open <paramref name="provider"/> with. Npgsql does not read URIs, so a <c>postgres://</c> /
    /// <c>postgresql://</c> URI is rewritten as the keyword string it stands for; anything else is returned unchanged.
    /// </summary>
    public static string ForOpen(string connectionString, DatabaseProvider provider) =>
        provider == DatabaseProvider.Postgres && IsPostgresUri(connectionString) && Keywords(connectionString) is { } keywords
            ? keywords
            : connectionString;

    /// <summary>The keyword form of a PostgreSQL URI, or null when the URI cannot be read.</summary>
    private static string? Keywords(string connectionString)
    {
        Uri uri;
        try
        {
            uri = new Uri(connectionString.Trim(), UriKind.Absolute);
        }
        catch (UriFormatException)
        {
            return null;
        }

        var builder = new DbConnectionStringBuilder { ["Host"] = uri.Host };
        if (uri.Port > 0) builder["Port"] = uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (uri.AbsolutePath.Trim('/') is { Length: > 0 } database) builder["Database"] = Uri.UnescapeDataString(database);

        // userinfo is "user[:password]", both percent-encoded; a password may hold a colon of its own.
        var userInfo = uri.UserInfo;
        if (userInfo.Length > 0)
        {
            var colon = userInfo.IndexOf(':');
            var (user, password) = colon < 0 ? (userInfo, null) : (userInfo[..colon], userInfo[(colon + 1)..]);
            if (user.Length > 0) builder["Username"] = Uri.UnescapeDataString(user);
            if (password is { Length: > 0 }) builder["Password"] = Uri.UnescapeDataString(password);
        }

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var (key, value) = equals < 0 ? (pair, string.Empty) : (pair[..equals], pair[(equals + 1)..]);
            var name = Uri.UnescapeDataString(key);
            builder[name.Equals("sslmode", StringComparison.OrdinalIgnoreCase) ? "SSL Mode" : name] = Uri.UnescapeDataString(value);
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// Name to show for <c>-c</c>: the saved profile name, or <c>host[:port]/database</c> for a raw connection string,
    /// which may carry a password and must never reach the screen.
    /// </summary>
    public static string DisplayName(string? option, FileConnectionStore store)
    {
        if (option is null) return EnvironmentVariable;
        if (store.Load().FirstOrDefault(p => p.Name.Equals(option, StringComparison.OrdinalIgnoreCase)) is { } profile) return profile.Name;

        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = option };
            var server = Value(builder, "Server", "Host", "Data Source", "Address", "Addr", "Network Address");
            if (server is null) return "connection string";

            var host = WithPort(server, Value(builder, "Port"));
            var database = Value(builder, "Database", "Initial Catalog");
            return database is null ? host : $"{host}/{database}";
        }
        catch (ArgumentException)
        {
            return "connection string";
        }
    }

    /// <summary>Appends a separate <c>Port</c> key unless the server value already carries a port.</summary>
    private static string WithPort(string server, string? port) =>
        port is null || server.Contains(':') || server.Contains(',') ? server : $"{server}:{port}";

    private static string? Value(DbConnectionStringBuilder builder, params string[] keys) =>
        keys.Select(key => builder.TryGetValue(key, out var value) ? value?.ToString() : null)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
