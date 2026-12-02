using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LazyTsql.Core.Connections;

/// <summary>A named connection; an existing file without a <c>provider</c> field keeps meaning SQL Server.</summary>
public sealed record ConnectionProfile(
    string Name,
    string ConnectionString,
    bool IsProduction = false,
    DatabaseProvider Provider = DatabaseProvider.SqlServer)
{
    /// <summary>The dialect <see cref="Provider"/> implies; computed, so it is never written to the store.</summary>
    [JsonIgnore]
    public SqlDialect Dialect => SqlDialect.For(Provider);
}

public static partial class ConnectionStringResolver
{
    [GeneratedRegex(@"\$\{(?<name>[A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex EnvironmentReference();

    /// <summary>Expands <c>${VAR}</c> references so secrets can stay out of the config file.</summary>
    public static string Resolve(string connectionString, Func<string, string?> getEnvironmentVariable) =>
        EnvironmentReference().Replace(connectionString, match =>
        {
            var name = match.Groups["name"].Value;
            return getEnvironmentVariable(name)
                ?? throw new InvalidOperationException($"Environment variable '{name}' referenced in the connection string is not set.");
        });
}
