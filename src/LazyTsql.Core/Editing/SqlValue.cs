using System.Globalization;

namespace LazyTsql.Core.Editing;

/// <summary>
/// Reads typed text as a value of a column type and writes values as SQL literals of the active dialect. Parsed values
/// have the .NET type the provider's reader returns for that column, so an edited cell looks like a read one. Dates and
/// times are ISO 8601 only: a literal such as 01/02/2024 means different days under different DATEFORMAT settings.
/// Without a dialect it reads and writes SQL Server.
/// </summary>
public static class SqlValue
{
    private const string Guid = "0f8fad5b-d9cb-469f-a165-70867728950e";

    private enum Kind
    {
        Ansi,
        Unicode,
        Integer,
        Exact,
        Approximate,
        Bit,
        Date,
        DateTime,
        SmallDateTime,
        DateTime2,
        DateTimeOffset,
        Time,
        Guid,
        Binary,
        // Postgres types that have no SQL Server equivalent.
        Text,
        Boolean,
        Timestamp,
        TimestampTz,
        Json,
        Bytea,
    }

    private static readonly Dictionary<string, Kind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["char"] = Kind.Ansi, ["varchar"] = Kind.Ansi, ["text"] = Kind.Ansi,
        ["nchar"] = Kind.Unicode, ["nvarchar"] = Kind.Unicode, ["ntext"] = Kind.Unicode, ["sysname"] = Kind.Unicode, ["xml"] = Kind.Unicode,
        ["tinyint"] = Kind.Integer, ["smallint"] = Kind.Integer, ["int"] = Kind.Integer, ["bigint"] = Kind.Integer,
        ["decimal"] = Kind.Exact, ["numeric"] = Kind.Exact, ["money"] = Kind.Exact, ["smallmoney"] = Kind.Exact,
        ["float"] = Kind.Approximate, ["real"] = Kind.Approximate,
        ["bit"] = Kind.Bit,
        ["date"] = Kind.Date, ["datetime"] = Kind.DateTime, ["smalldatetime"] = Kind.SmallDateTime, ["datetime2"] = Kind.DateTime2,
        ["datetimeoffset"] = Kind.DateTimeOffset, ["time"] = Kind.Time,
        ["uniqueidentifier"] = Kind.Guid,
        ["binary"] = Kind.Binary, ["varbinary"] = Kind.Binary, ["image"] = Kind.Binary,
    };

    // Type names as Postgres spells them, including the spelled-out forms the catalog reports.
    private static readonly Dictionary<string, Kind> PostgresKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["smallint"] = Kind.Integer, ["int2"] = Kind.Integer, ["smallserial"] = Kind.Integer, ["serial2"] = Kind.Integer,
        ["integer"] = Kind.Integer, ["int"] = Kind.Integer, ["int4"] = Kind.Integer, ["serial"] = Kind.Integer, ["serial4"] = Kind.Integer,
        ["bigint"] = Kind.Integer, ["int8"] = Kind.Integer, ["bigserial"] = Kind.Integer, ["serial8"] = Kind.Integer,
        ["numeric"] = Kind.Exact, ["decimal"] = Kind.Exact, ["money"] = Kind.Exact,
        ["real"] = Kind.Approximate, ["float4"] = Kind.Approximate,
        ["double precision"] = Kind.Approximate, ["float8"] = Kind.Approximate, ["float"] = Kind.Approximate,
        ["boolean"] = Kind.Boolean, ["bool"] = Kind.Boolean,
        ["text"] = Kind.Text, ["varchar"] = Kind.Text, ["character varying"] = Kind.Text, ["char"] = Kind.Text,
        ["character"] = Kind.Text, ["bpchar"] = Kind.Text, ["citext"] = Kind.Text, ["name"] = Kind.Text,
        ["inet"] = Kind.Text, ["cidr"] = Kind.Text, ["macaddr"] = Kind.Text, ["macaddr8"] = Kind.Text,
        ["json"] = Kind.Json, ["jsonb"] = Kind.Json,
        ["uuid"] = Kind.Guid,
        ["bytea"] = Kind.Bytea,
        ["date"] = Kind.Date,
        ["timestamp"] = Kind.Timestamp, ["timestamp without time zone"] = Kind.Timestamp,
        ["timestamptz"] = Kind.TimestampTz, ["timestamp with time zone"] = Kind.TimestampTz,
        ["time"] = Kind.Time, ["time without time zone"] = Kind.Time,
    };

    private static readonly string[] DateTimeFormats =
        [.. from separator in new[] { " ", "'T'" } from time in new[] { "HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF" } select $"yyyy-MM-dd{separator}{time}", "yyyy-MM-dd"];

    private static readonly string[] OffsetFormats =
        [.. from format in DateTimeFormats.SkipLast(1) from zone in new[] { " zzz", "zzz" } select format + zone];

    private static readonly string[] TimeFormats = [@"hh\:mm", @"hh\:mm\:ss", @"hh\:mm\:ss\.FFFFFFF"];

    /// <summary>The type name without its length or precision: <c>decimal(10,2)</c> is <c>decimal</c>.</summary>
    public static string BaseType(string typeName)
    {
        var open = typeName.IndexOf('(');
        return (open < 0 ? typeName : typeName[..open]).Trim().ToLowerInvariant();
    }

    /// <summary>Whether <see cref="Literal"/> can write a SQL Server value of this type.</summary>
    public static bool IsSupported(string typeName) => IsSupported(typeName, SqlDialect.SqlServer);

    /// <summary>Whether <see cref="Literal"/> can write a value of this type for <paramref name="dialect"/>.</summary>
    public static bool IsSupported(string typeName, SqlDialect dialect) => TryKind(typeName, dialect, out _);

    /// <summary>Bracket-quotes a name, as SQL Server does; the overload with a dialect quotes for another provider.</summary>
    public static string Quote(string name) => Quote(name, SqlDialect.SqlServer);

    /// <summary>Quotes <paramref name="name"/> the way <paramref name="dialect"/> does, doubling its delimiter.</summary>
    public static string Quote(string name, SqlDialect dialect) =>
        dialect.Provider == DatabaseProvider.Postgres
            ? dialect.QuoteIdentifier(name.Replace("\"", "\"\"", StringComparison.Ordinal))
            : dialect.QuoteIdentifier(name.Replace("]", "]]", StringComparison.Ordinal));

    /// <summary>Reads <paramref name="text"/> as a SQL Server value; see the overload with a dialect.</summary>
    public static bool TryParse(string text, string typeName, out object? value, out string? error) =>
        TryParse(text, typeName, SqlDialect.SqlServer, out value, out error);

    /// <summary>
    /// Reads <paramref name="text"/> as a value of <paramref name="typeName"/> for <paramref name="dialect"/>. Only the
    /// error message explains a rejected value; <see cref="IsSupported"/> says whether the type is written at all.
    /// </summary>
    public static bool TryParse(string text, string typeName, SqlDialect dialect, out object? value, out string? error)
    {
        var type = BaseType(typeName);
        var kind = KindOf(typeName, dialect);
        var single = type is "real" or "float4";
        value = kind switch
        {
            Kind.Ansi or Kind.Unicode or Kind.Text or Kind.Json => text,
            Kind.Integer => ParseInteger(text, type, dialect),
            Kind.Exact => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact : null,
            Kind.Approximate => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) && (!single || float.IsFinite((float)number))
                ? single ? (object)(float)number : number
                : null,
            Kind.Bit => text.Trim().ToLowerInvariant() switch { "1" or "true" => true, "0" or "false" => false, _ => null },
            Kind.Boolean => text.Trim().ToLowerInvariant() switch { "1" or "true" or "t" or "yes" => true, "0" or "false" or "f" or "no" => false, _ => null },
            Kind.Date => DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            Kind.DateTime or Kind.SmallDateTime or Kind.DateTime2 =>
                DateTime.TryParseExact(text.Trim(), DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime) ? dateTime : null,
            Kind.DateTimeOffset =>
                DateTimeOffset.TryParseExact(text.Trim(), OffsetFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset) ? offset : null,
            Kind.Timestamp => DateTime.TryParseExact(text.Trim(), DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp) ? stamp : null,
            Kind.TimestampTz => DateTimeOffset.TryParseExact(text.Trim(), OffsetFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var zoned)
                ? zoned
                : DateTime.TryParseExact(text.Trim(), DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var plain) ? plain : null,
            Kind.Time => TimeSpan.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, out var time) && time < TimeSpan.FromDays(1) ? time : null,
            Kind.Guid => System.Guid.TryParse(text.Trim(), out var guid) ? guid : null,
            Kind.Binary => ParseBinary(text.Trim()),
            Kind.Bytea => ParseBytea(text.Trim()),
            _ => null,
        };

        error = value is null ? $"{type} expects {Expected(kind, type)}." : null;
        return value is not null;
    }

    /// <summary>Writes a SQL Server literal; the overload with a dialect writes another provider's.</summary>
    public static string Literal(object? value, string typeName) => Literal(value, typeName, SqlDialect.SqlServer);

    /// <summary>Writes <paramref name="value"/> as a literal <paramref name="dialect"/> reads as a value of this type.</summary>
    public static string Literal(object? value, string typeName, SqlDialect dialect)
    {
        if (value is null) return "NULL";
        var type = BaseType(typeName);
        return KindOf(typeName, dialect) switch
        {
            Kind.Unicode => Text(value, unicode: true),
            Kind.Ansi => Text(value, unicode: ((string)value).Any(c => c > 127)),
            Kind.Text or Kind.Json => QuotedText((string)value),
            Kind.Integer or Kind.Exact => Convert.ToString(value, CultureInfo.InvariantCulture)!,
            Kind.Approximate => value is float single ? single.ToString("R", CultureInfo.InvariantCulture) : Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture),
            Kind.Bit => (bool)value ? "1" : "0",
            Kind.Boolean => (bool)value ? "true" : "false",
            Kind.Date => Quoted((DateTime)value, "yyyy-MM-dd"),
            Kind.DateTime => Quoted((DateTime)value, "yyyy-MM-dd'T'HH:mm:ss.fff"),
            Kind.SmallDateTime => Quoted((DateTime)value, "yyyy-MM-dd'T'HH:mm:ss"),
            Kind.DateTime2 => Quoted((DateTime)value, "yyyy-MM-dd'T'HH:mm:ss.fffffff"),
            Kind.DateTimeOffset => $"'{((DateTimeOffset)value).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture)}'",
            Kind.Timestamp => Quoted((DateTime)value, "yyyy-MM-dd HH:mm:ss.ffffff"),
            Kind.TimestampTz => TimestampTz(value),
            Kind.Time => dialect.Provider == DatabaseProvider.Postgres
                ? Quoted((TimeSpan)value, @"hh\:mm\:ss\.ffffff")
                : $"'{((TimeSpan)value).ToString(@"hh\:mm\:ss\.fffffff", CultureInfo.InvariantCulture)}'",
            Kind.Guid => $"'{(Guid)value:D}'",
            Kind.Binary => "0x" + Convert.ToHexString((byte[])value),
            Kind.Bytea => @"'\x" + Convert.ToHexString((byte[])value) + "'",
            _ => throw new NotSupportedException($"lazytsql cannot write {type} values."),
        };
    }

    private static string TimestampTz(object value) => value switch
    {
        // A timestamptz read back through Npgsql is a UTC DateTime: writing it without the offset would move the instant.
        DateTime utc when utc.Kind == DateTimeKind.Utc => $"'{utc.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)}+00:00'",
        DateTime plain => Quoted(plain, "yyyy-MM-dd HH:mm:ss.ffffff"),
        DateTimeOffset offset => $"'{offset.ToString("yyyy-MM-dd HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture)}'",
        _ => throw new NotSupportedException($"lazytsql cannot write {value.GetType().Name} values as timestamptz."),
    };

    private static object? ParseInteger(string text, string type, SqlDialect dialect)
    {
        if (!long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) return null;
        var (min, max) = Range(type);
        if (number < min || number > max) return null;
        if (dialect.Provider == DatabaseProvider.Postgres)
        {
            return type switch
            {
                "smallint" or "int2" or "smallserial" or "serial2" => (object)(short)number,
                "integer" or "int" or "int4" or "serial" or "serial4" => (int)number,
                _ => number,
            };
        }

        return type switch
        {
            "tinyint" => (object)(byte)number,
            "smallint" => (short)number,
            "int" => (int)number,
            _ => number,
        };
    }

    private static (long Min, long Max) Range(string type) => type switch
    {
        "tinyint" => (byte.MinValue, byte.MaxValue),
        "smallint" or "int2" or "smallserial" or "serial2" => (short.MinValue, short.MaxValue),
        "int" or "integer" or "int4" or "serial" or "serial4" => (int.MinValue, int.MaxValue),
        _ => (long.MinValue, long.MaxValue),
    };

    private static byte[]? ParseBinary(string text)
    {
        if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.Length % 2 != 0) return null;
        return FromHex(text.AsSpan(2));
    }

    private static byte[]? ParseBytea(string text)
    {
        if (!text.StartsWith(@"\x", StringComparison.OrdinalIgnoreCase) || text.Length % 2 != 0) return null;
        return FromHex(text.AsSpan(2));
    }

    private static byte[]? FromHex(ReadOnlySpan<char> hex)
    {
        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Expected(Kind kind, string type) => kind switch
    {
        Kind.Integer => $"a whole number from {Range(type).Min} to {Range(type).Max}",
        Kind.Exact => "a number such as 12.50",
        Kind.Approximate => "a number such as 1.5 or 2E-3",
        Kind.Bit => "1 or 0",
        Kind.Boolean => "true or false",
        Kind.Date => "yyyy-MM-dd",
        Kind.DateTimeOffset => "yyyy-MM-dd HH:mm:ss +hh:mm",
        Kind.DateTime or Kind.SmallDateTime or Kind.DateTime2 => "yyyy-MM-dd HH:mm:ss",
        Kind.Timestamp or Kind.TimestampTz => "yyyy-MM-dd HH:mm:ss",
        Kind.Time => "HH:mm:ss",
        Kind.Guid => $"a GUID such as {Guid}",
        Kind.Binary => "hexadecimal bytes such as 0x1FA0",
        Kind.Bytea => @"hexadecimal bytes such as \x1FA0",
        _ => "text",
    };

    private static string Text(object value, bool unicode) =>
        $"{(unicode ? "N" : string.Empty)}'{((string)value).Replace("'", "''", StringComparison.Ordinal)}'";

    private static string QuotedText(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string Quoted(DateTime value, string format) => $"'{value.ToString(format, CultureInfo.InvariantCulture)}'";

    private static string Quoted(TimeSpan value, string format) => $"'{value.ToString(format, CultureInfo.InvariantCulture)}'";

    /// <summary>The kind of value <paramref name="typeName"/> holds; throws when the dialect has no literal for it.</summary>
    private static Kind KindOf(string typeName, SqlDialect dialect) =>
        TryKind(typeName, dialect, out var kind) ? kind : throw new NotSupportedException($"lazytsql cannot write {BaseType(typeName)} values.");

    private static bool TryKind(string typeName, SqlDialect dialect, out Kind kind)
    {
        var postgres = dialect.Provider == DatabaseProvider.Postgres;
        var map = postgres ? PostgresKinds : Kinds;
        if (map.TryGetValue(BaseType(typeName), out kind)) return true;
        // "timestamp(6) with time zone" keeps its precision between the parts of the name.
        return postgres && map.TryGetValue(WithoutPrecision(typeName), out kind);
    }

    private static string WithoutPrecision(string typeName)
    {
        var text = typeName;
        var open = text.IndexOf('(');
        while (open >= 0)
        {
            var close = text.IndexOf(')', open + 1);
            if (close < 0) break;
            text = text.Remove(open, close - open + 1);
            open = text.IndexOf('(', open);
        }

        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    }
}
