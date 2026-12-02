namespace LazyTsql.Core;

/// <summary>The engine behind a connection; the value is persisted in <c>connections.json</c>.</summary>
public enum DatabaseProvider
{
    SqlServer = 0,
    Postgres = 1,
}

/// <summary>
/// How a provider spells the parts of SQL that Core builds itself: identifier quoting,
/// the schema used when none is written, whether batches are separated by <c>GO</c>, and the words
/// syntax highlighting and completion treat as keywords or type names.
/// </summary>
public sealed class SqlDialect
{
    // Statement words, as SQL Server spells them. They are the first half of today's SqlTokenizer keyword set.
    private static readonly string[] SqlServerKeywords =
    [
        "ADD", "ALL", "ALTER", "AND", "ANY", "APPLY", "AS", "ASC", "BACKUP", "BEGIN", "BETWEEN", "BREAK", "BY",
        "CASCADE", "CASE", "CAST", "CATCH", "CHECK", "CLOSE", "COLUMN", "COMMIT", "CONSTRAINT", "CONTINUE", "CONVERT",
        "CREATE", "CROSS", "CURSOR", "DATABASE", "DEALLOCATE", "DECLARE", "DEFAULT", "DELETE", "DENY", "DESC", "DISTINCT",
        "DROP", "ELSE", "END", "ESCAPE", "EXCEPT", "EXEC", "EXECUTE", "EXISTS", "FETCH", "FOR", "FOREIGN", "FROM", "FULL",
        "FUNCTION", "GO", "GOTO", "GRANT", "GROUP", "HAVING", "IDENTITY", "IF", "IN", "INDEX", "INNER", "INSERT",
        "INTERSECT", "INTO", "IS", "JOIN", "KEY", "LEFT", "LIKE", "MATCHED", "MERGE", "NEXT", "NOCOUNT", "NOLOCK", "NOT",
        "NULL", "OF", "OFF", "OFFSET", "ON", "ONLY", "OPEN", "OR", "ORDER", "OUTER", "OUTPUT", "OVER", "PARTITION",
        "PERCENT", "PIVOT", "PRIMARY", "PRINT", "PROC", "PROCEDURE", "RAISERROR", "REFERENCES", "RETURN", "RETURNS",
        "REVOKE", "RIGHT", "ROLLBACK", "ROWS", "SAVE", "SCHEMA", "SELECT", "SET", "TABLE", "THEN", "THROW", "TIES", "TO",
        "TOP", "TRAN", "TRANSACTION", "TRIGGER", "TRUNCATE", "TRY", "UNION", "UNIQUE", "UNPIVOT", "UPDATE", "USE",
        "USING", "VALUES", "VIEW", "WAITFOR", "WHEN", "WHERE", "WHILE", "WITH",
    ];

    // Type names, as SQL Server spells them; they follow the keywords so the combined set keeps its order.
    private static readonly string[] SqlServerDataTypes =
    [
        "BIGINT", "BINARY", "BIT", "CHAR", "DATE", "DATETIME", "DATETIME2", "DATETIMEOFFSET", "DECIMAL", "FLOAT", "INT",
        "MAX", "MONEY", "NCHAR", "NTEXT", "NUMERIC", "NVARCHAR", "REAL", "SMALLDATETIME", "SMALLINT", "SMALLMONEY",
        "SQL_VARIANT", "TEXT", "TIME", "TINYINT", "UNIQUEIDENTIFIER", "VARBINARY", "VARCHAR", "XML",
    ];

    // Statement words, as Postgres spells them; LIKE and its ILIKE variant, LIMIT and RETURNING included.
    private static readonly string[] PostgresKeywords =
    [
        "ADD", "ALL", "ALTER", "ANALYZE", "AND", "ANY", "ARRAY", "AS", "ASC", "ASYMMETRIC", "AUTHORIZATION", "BEGIN", "BETWEEN",
        "BOTH", "BY", "CALL", "CASCADE", "CASE", "CAST", "CHECK", "COLLATE", "COLUMN", "COMMENT", "COMMIT", "CONCURRENTLY",
        "CONFLICT", "CONSTRAINT", "CREATE", "CROSS", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "CURSOR",
        "DATABASE", "DEFAULT", "DEFERRABLE", "DELETE", "DESC", "DISTINCT", "DO", "DROP", "EACH", "ELSE", "END", "ESCAPE",
        "EXCEPT", "EXCLUDE", "EXECUTE", "EXISTS", "EXPLAIN", "FALSE", "FETCH", "FILTER", "FIRST", "FOR", "FOREIGN", "FROM",
        "FULL", "FUNCTION", "GENERATED", "GRANT", "GROUP", "HAVING", "IF", "ILIKE", "IN", "INDEX", "INHERITS", "INNER",
        "INSERT", "INTERSECT", "INTO", "IS", "ISNULL", "JOIN", "KEY", "LANGUAGE", "LAST", "LATERAL", "LEFT", "LIKE", "LIMIT",
        "LOCALTIME", "LOCALTIMESTAMP", "LOCK", "MATERIALIZED", "NATURAL", "NOT", "NOTHING", "NOTNULL", "NULL", "NULLS", "OF",
        "OFFSET", "ON", "ONLY", "OR", "ORDER", "OUTER", "OVER", "OVERLAPS", "OWNER", "PARTITION", "PLACING", "PRIMARY",
        "PROCEDURE", "REFERENCES", "REFRESH", "RETURNING", "RETURNS", "REVOKE", "RIGHT", "ROLLBACK", "ROW", "ROWS", "SCHEMA",
        "SELECT", "SEQUENCE", "SET", "SIMILAR", "SOME", "SYMMETRIC", "TABLE", "TABLESAMPLE", "TEMP", "TEMPORARY", "THEN",
        "TIES", "TO", "TRANSACTION", "TRIGGER", "TRUE", "TRUNCATE", "TYPE", "UNION", "UNIQUE", "UPDATE", "USING", "VACUUM",
        "VALUES", "VARIADIC", "VERBOSE", "VIEW", "WHEN", "WHERE", "WINDOW", "WITH", "WITHIN", "WITHOUT", "WORK", "ZONE",
    ];

    // Type names, as Postgres spells them. A multi-word type (DOUBLE PRECISION) is one entry per word.
    private static readonly string[] PostgresDataTypes =
    [
        "BIGINT", "BIGSERIAL", "BIT", "BOOL", "BOOLEAN", "BOX", "BPCHAR", "BYTEA", "CHAR", "CHARACTER", "CIDR", "CIRCLE",
        "DATE", "DECIMAL", "DOUBLE", "FLOAT", "FLOAT4", "FLOAT8", "INET", "INT", "INT2", "INT4", "INT8", "INTEGER",
        "INTERVAL", "JSON", "JSONB", "LINE", "LSEG", "MACADDR", "MACADDR8", "MONEY", "NAME", "NUMERIC", "PATH", "POINT",
        "POLYGON", "PRECISION", "REAL", "SERIAL", "SERIAL2", "SERIAL4", "SERIAL8", "SMALLINT", "SMALLSERIAL", "TEXT", "TIME",
        "TIMESTAMP", "TIMESTAMPTZ", "TIMETZ", "TSQUERY", "TSVECTOR", "UUID", "VARBIT", "VARCHAR", "XML",
    ];

    private readonly Func<string, string> _quoteIdentifier;

    private SqlDialect(
        DatabaseProvider provider,
        string defaultSchema,
        bool hasBatchSeparator,
        Func<string, string> quoteIdentifier,
        IReadOnlyCollection<string> keywords,
        IReadOnlyCollection<string> dataTypes)
    {
        Provider = provider;
        DefaultSchema = defaultSchema;
        HasBatchSeparator = hasBatchSeparator;
        _quoteIdentifier = quoteIdentifier;
        Keywords = Set(keywords);
        DataTypes = Set(dataTypes);
        var reserved = new HashSet<string>(keywords, StringComparer.OrdinalIgnoreCase);
        reserved.UnionWith(dataTypes);
        ReservedWords = reserved;
    }

    public static SqlDialect SqlServer { get; } =
        new(DatabaseProvider.SqlServer, "dbo", hasBatchSeparator: true, identifier => $"[{identifier}]", SqlServerKeywords, SqlServerDataTypes);

    public static SqlDialect Postgres { get; } =
        new(DatabaseProvider.Postgres, "public", hasBatchSeparator: false, identifier => $"\"{identifier}\"", PostgresKeywords, PostgresDataTypes);

    public DatabaseProvider Provider { get; }

    /// <summary>Schema that names resolve to when the query leaves it out: <c>dbo</c> or <c>public</c>.</summary>
    public string DefaultSchema { get; }

    /// <summary>Whether a line holding <c>GO</c> ends a batch, as SQL Server does and Postgres does not.</summary>
    public bool HasBatchSeparator { get; }

    /// <summary>The statement words this provider highlights, such as <c>SELECT</c>, <c>LIMIT</c> or <c>RETURNING</c>.</summary>
    public IReadOnlySet<string> Keywords { get; }

    /// <summary>The type names this provider highlights, such as <c>NVARCHAR</c> or <c>JSONB</c>.</summary>
    public IReadOnlySet<string> DataTypes { get; }

    /// <summary>
    /// <see cref="Keywords"/> and <see cref="DataTypes"/> together: the words highlighting marks and completion
    /// never suggests as a name.
    /// </summary>
    public IReadOnlySet<string> ReservedWords { get; }

    public static SqlDialect For(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.SqlServer => SqlServer,
        DatabaseProvider.Postgres => Postgres,
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown database provider."),
    };

    /// <summary>Quotes <paramref name="identifier"/> the way this provider does: <c>[name]</c> or <c>"name"</c>.</summary>
    public string QuoteIdentifier(string identifier) => _quoteIdentifier(identifier);

    /// <summary>Whether <paramref name="word"/> is one of this provider's keywords or type names.</summary>
    public bool IsReservedWord(string word) => ReservedWords.Contains(word);

    /// <summary>
    /// Whether this provider reads <paramref name="name"/> as written, with no quotes: a regular identifier that is not
    /// one of its reserved words. SQL Server allows <c>#</c>, <c>@</c> and a leading <c>#</c>; Postgres allows <c>$</c>.
    /// </summary>
    public bool IsRegularIdentifier(string name)
    {
        var sqlServer = Provider == DatabaseProvider.SqlServer;
        if (name.Length == 0) return false;
        if (!(char.IsLetter(name[0]) || name[0] == '_' || (sqlServer && name[0] == '#'))) return false;
        foreach (var c in name)
        {
            var allowed = char.IsLetterOrDigit(c) || c is '_' or '$' || (sqlServer && c is '#' or '@');
            if (!allowed) return false;
        }

        return !ReservedWords.Contains(name);
    }

    private static HashSet<string> Set(IReadOnlyCollection<string> words) => new(words, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Reads the tag of a Postgres dollar-quoted string: <c>$$</c> or <c>$tag$</c>.</summary>
internal static class DollarQuote
{
    /// <summary>
    /// Whether a dollar-quote opener starts at <paramref name="index"/>; <paramref name="tag"/> is the whole opener
    /// (<c>$$</c> or <c>$tag$</c>) and also closes the string.
    /// </summary>
    public static bool TryRead(string text, int index, out string tag)
    {
        tag = string.Empty;
        if (index < 0 || index >= text.Length || text[index] != '$') return false;
        var i = index + 1;
        if (i < text.Length && text[i] == '$')
        {
            tag = "$$";
            return true;
        }

        if (i >= text.Length || !(char.IsAsciiLetter(text[i]) || text[i] == '_')) return false;
        i++;
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_')) i++;
        if (i >= text.Length || text[i] != '$') return false;
        tag = text[index..(i + 1)];
        return true;
    }
}
