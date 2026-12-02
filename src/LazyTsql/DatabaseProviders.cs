using LazyTsql.Core;
using LazyTsql.Postgres;
using LazyTsql.SqlServer;

namespace LazyTsql;

/// <summary>
/// The connector of each provider. Core only knows <see cref="IDatabaseConnector"/>, so the choice of driver is made
/// once per connection string instead of being fixed when the program starts.
/// </summary>
public static class DatabaseProviders
{
    /// <summary>Creates the connector that opens a connection of <paramref name="provider"/>.</summary>
    public static IDatabaseConnector Connector(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.Postgres => new PostgresConnector(),
        _ => new SqlServerConnector(),
    };
}
