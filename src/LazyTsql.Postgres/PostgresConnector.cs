using LazyTsql.Core;
using Npgsql;

namespace LazyTsql.Postgres;

public sealed class PostgresConnector : IDatabaseConnector
{
    public async Task<IDatabaseSession> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = "lazytsql" };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return new PostgresSession(connection, string.IsNullOrEmpty(builder.Database) ? null : builder.Database);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
