using LazyTsql.Core;

namespace LazyTsql.Tui;

/// <summary>Which database a database picker starts on: the user's own databases before the server's system ones.</summary>
public static class DatabaseChoice
{
    private static readonly HashSet<string> SqlServerSystem = new(StringComparer.OrdinalIgnoreCase) { "master", "tempdb", "model", "msdb" };
    private static readonly HashSet<string> PostgresSystem = new(StringComparer.Ordinal) { "postgres" };

    public static bool IsSystem(string database, DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.Postgres => PostgresSystem.Contains(database),
        _ => SqlServerSystem.Contains(database),
    };

    /// <summary>
    /// The index to preselect: the current database when it is not a system one (a login's own default), otherwise the
    /// first that is not, otherwise the current one. <paramref name="databases"/> must not be empty.
    /// </summary>
    public static int DefaultIndex(IReadOnlyList<string> databases, string current, DatabaseProvider provider)
    {
        var comparison = provider == DatabaseProvider.Postgres ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var currentIndex = databases.ToList().FindIndex(name => name.Equals(current, comparison));
        if (currentIndex >= 0 && !IsSystem(current, provider)) return currentIndex;
        var user = databases.ToList().FindIndex(name => !IsSystem(name, provider));
        if (user >= 0) return user;
        return Math.Max(0, currentIndex);
    }
}
