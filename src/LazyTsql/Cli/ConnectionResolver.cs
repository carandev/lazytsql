using System.Data.Common;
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
        || value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase);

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
