namespace LazyTsql.Postgres;

/// <summary>Renders PostgreSQL type metadata as the declaration a developer would write.</summary>
public static class PostgresTypeFormatter
{
    /// <summary>
    /// Formats a column's type declaration. <paramref name="typeName"/> may be any spelling PostgreSQL or Npgsql
    /// reports (<c>character varying</c>, <c>varchar</c>, <c>int4</c>, <c>integer[]</c>); <paramref name="length"/> is the
    /// declared length of a character or bit type, and <paramref name="precision"/> is <c>numeric(p,s)</c>'s precision or
    /// the fractional seconds of a time type.
    /// </summary>
    public static string Format(string typeName, int? length = null, int? precision = null, int? scale = null)
    {
        var (name, suffix) = SplitArray(typeName);
        var canonical = Canonical(name);
        var formatted = canonical switch
        {
            "varchar" or "char" or "varbit" or "bit" => length is null ? canonical : $"{canonical}({length})",
            "numeric" => (precision, scale) switch
            {
                (null, _) => "numeric",
                (_, null) => $"numeric({precision})",
                _ => $"numeric({precision},{scale})",
            },
            // A time type with the default precision is written without one, unlike SQL Server's datetime2(7).
            "timestamp" or "timestamptz" or "time" or "timetz" =>
                precision is null or >= 6 ? canonical : $"{canonical}({precision})",
            _ => canonical,
        };
        return formatted + suffix;
    }

    /// <summary>Splits a trailing <c>[]</c> array marker off the element type, so the element is formatted as usual.</summary>
    private static (string Name, string Suffix) SplitArray(string typeName)
    {
        var trimmed = typeName.Trim();
        var marker = trimmed.IndexOf('[');
        return marker < 0 ? (trimmed, string.Empty) : (trimmed[..marker], trimmed[marker..]);
    }

    /// <summary>Maps every spelling of a PostgreSQL type to the short form developers write.</summary>
    private static string Canonical(string typeName) => typeName.Trim().ToLowerInvariant() switch
    {
        "character varying" or "varchar" => "varchar",
        "character" or "char" or "bpchar" => "char",
        "int2" or "smallint" or "smallserial" or "serial2" => "smallint",
        "int" or "int4" or "integer" or "serial" or "serial4" => "integer",
        "int8" or "bigint" or "bigserial" or "serial8" => "bigint",
        "decimal" or "numeric" => "numeric",
        "float4" or "real" => "real",
        "float8" or "double precision" => "double precision",
        "bool" or "boolean" => "boolean",
        "timestamp without time zone" or "timestamp" => "timestamp",
        "timestamp with time zone" or "timestamptz" => "timestamptz",
        "time without time zone" or "time" => "time",
        "time with time zone" or "timetz" => "timetz",
        "bit varying" or "varbit" => "varbit",
        var other => other,
    };
}
