namespace LazyTsql.Core;

/// <summary>The engine behind a connection; the value is persisted in <c>connections.json</c>.</summary>
public enum DatabaseProvider
{
    SqlServer = 0,
    Postgres = 1,
}

/// <summary>
/// How a provider spells the parts of SQL that Core builds itself: identifier quoting,
/// the schema used when none is written, and whether batches are separated by <c>GO</c>.
/// </summary>
public sealed class SqlDialect
{
    private readonly Func<string, string> _quoteIdentifier;

    private SqlDialect(DatabaseProvider provider, string defaultSchema, bool hasBatchSeparator, Func<string, string> quoteIdentifier)
    {
        Provider = provider;
        DefaultSchema = defaultSchema;
        HasBatchSeparator = hasBatchSeparator;
        _quoteIdentifier = quoteIdentifier;
    }

    public static SqlDialect SqlServer { get; } =
        new(DatabaseProvider.SqlServer, "dbo", hasBatchSeparator: true, identifier => $"[{identifier}]");

    public static SqlDialect Postgres { get; } =
        new(DatabaseProvider.Postgres, "public", hasBatchSeparator: false, identifier => $"\"{identifier}\"");

    public DatabaseProvider Provider { get; }

    /// <summary>Schema that names resolve to when the query leaves it out: <c>dbo</c> or <c>public</c>.</summary>
    public string DefaultSchema { get; }

    /// <summary>Whether a line holding <c>GO</c> ends a batch, as SQL Server does and Postgres does not.</summary>
    public bool HasBatchSeparator { get; }

    public static SqlDialect For(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.SqlServer => SqlServer,
        DatabaseProvider.Postgres => Postgres,
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown database provider."),
    };

    /// <summary>Quotes <paramref name="identifier"/> the way this provider does: <c>[name]</c> or <c>"name"</c>.</summary>
    public string QuoteIdentifier(string identifier) => _quoteIdentifier(identifier);
}
