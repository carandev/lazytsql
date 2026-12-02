namespace LazyTsql.Postgres.Tests;

public class PostgresTypeFormatterTests
{
    [Theory]
    [InlineData("text", null, null, null, "text")]
    [InlineData("character varying", 100, null, null, "varchar(100)")]
    [InlineData("varchar", 50, null, null, "varchar(50)")]
    [InlineData("character varying", null, null, null, "varchar")]
    [InlineData("character", 1, null, null, "char(1)")]
    [InlineData("bpchar", 10, null, null, "char(10)")]
    [InlineData("integer", 4, 32, 0, "integer")]
    [InlineData("int4", null, null, null, "integer")]
    [InlineData("bigint", 8, 64, 0, "bigint")]
    [InlineData("smallint", 2, 16, 0, "smallint")]
    [InlineData("numeric", null, 10, 2, "numeric(10,2)")]
    [InlineData("decimal", null, 12, 4, "numeric(12,4)")]
    [InlineData("numeric", null, null, null, "numeric")]
    [InlineData("real", 4, 24, null, "real")]
    [InlineData("double precision", 8, 53, null, "double precision")]
    [InlineData("boolean", 1, null, null, "boolean")]
    [InlineData("uuid", 16, null, null, "uuid")]
    [InlineData("bytea", null, null, null, "bytea")]
    [InlineData("date", 4, null, null, "date")]
    [InlineData("timestamp without time zone", 8, null, null, "timestamp")]
    [InlineData("timestamp without time zone", 8, 3, null, "timestamp(3)")]
    [InlineData("timestamp with time zone", 8, 6, null, "timestamptz")]
    [InlineData("timestamptz", 8, 0, null, "timestamptz(0)")]
    [InlineData("time without time zone", 8, 6, null, "time")]
    [InlineData("bit varying", 8, null, null, "varbit(8)")]
    [InlineData("json", null, null, null, "json")]
    [InlineData("jsonb", null, null, null, "jsonb")]
    [InlineData("integer[]", null, null, null, "integer[]")]
    [InlineData("character varying[]", null, null, null, "varchar[]")]
    public void Formats_declarations(string type, int? length, int? precision, int? scale, string expected)
    {
        Assert.Equal(expected, PostgresTypeFormatter.Format(type, length, precision, scale));
    }
}
