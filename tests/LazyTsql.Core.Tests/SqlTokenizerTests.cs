using LazyTsql.Core.Syntax;

namespace LazyTsql.Core.Tests;

public class SqlTokenizerTests
{
    // One letter per character: P plain, K keyword, S string, C comment, N number, V variable.
    private static string[] Kinds(params string[] lines) =>
        SqlTokenizer.Classify(lines).Select(line => new string(line.Select(kind => "PKSCNV"[(int)kind]).ToArray())).ToArray();

    [Fact]
    public void Keywords_are_case_insensitive_and_identifiers_stay_plain()
    {
        Assert.Equal(["KKKKKKPNPKKKKPPPPPPPPPPP"], Kinds("select 1 FROM dbo.users;"));
    }

    [Fact]
    public void A_word_after_a_dot_is_a_member_name_not_a_keyword()
    {
        Assert.Equal(["PPPPPPPKKKK"], Kinds("a.date date"));
    }

    [Fact]
    public void Strings_keep_escaped_quotes_and_the_N_prefix()
    {
        Assert.Equal(["KKKKKKPSSSSSSSSSSSSSSSPPN"], Kinds("SELECT N'it''s select', 1"));
    }

    [Fact]
    public void Comments_nest_and_span_lines()
    {
        Assert.Equal(
            ["KKKKKKPCCCCCCCCC", "CCCCCCCCCCPN", "CCCCCCCCCCC"],
            Kinds("SELECT /* a /* b", "*/ from */ 1", "-- select 1"));
    }

    [Fact]
    public void Bracketed_and_quoted_identifiers_are_plain_even_when_they_are_keywords()
    {
        Assert.Equal(["KKKKKKPPPPPPPPPPPPPPPPPPPP"], Kinds("SELECT [select]]x], \"from\""));
    }

    [Fact]
    public void Numbers_and_variables_are_recognized()
    {
        Assert.Equal(["KKKKKKKPVVPNPNNNNPNNNNPVVVVVVVVVV"], Kinds("DECLARE @x=1+3.14+0xFF+@@ROWCOUNT"));
    }

    [Fact]
    public void An_unterminated_string_runs_to_the_end_of_the_script()
    {
        Assert.Equal(["KKKKKKPSSSS", "SSSS"], Kinds("SELECT 'abc", "from"));
    }

    // The same classification, with the gives dialect's keywords and quoting rules.
    private static string[] KindsWith(SqlDialect dialect, params string[] lines) =>
        SqlTokenizer.Classify(lines, dialect).Select(line => new string(line.Select(kind => "PKSCNV"[(int)kind]).ToArray())).ToArray();

    [Fact]
    public void Classify_without_a_dialect_is_SQL_Server()
    {
        Assert.Equal(
            Kinds("select [a b], \"from\" -- x"),
            KindsWith(SqlDialect.SqlServer, "select [a b], \"from\" -- x"));
    }

    [Fact]
    public void Postgres_reads_brackets_as_punctuation_so_a_bracketed_keyword_stays_a_keyword()
    {
        Assert.Equal(["KKKKKKPPPPPPPPP"], Kinds("SELECT [select]"));
        Assert.Equal(["KKKKKK" + "PP" + "KKKKKK" + "P"], KindsWith(SqlDialect.Postgres, "SELECT [select]"));
    }

    [Fact]
    public void Postgres_highlights_its_own_keywords()
    {
        // LIMIT 10 RETURNING id ILIKE 'x'
        var expected = "KKKKK" + "P" + "NN" + "P" + new string('K', 9) + "P" + "PP" + "P" + "KKKKK" + "P" + "SSS";

        Assert.Equal([expected], KindsWith(SqlDialect.Postgres, "LIMIT 10 RETURNING id ILIKE 'x'"));
        // SQL Server knows none of those words: only the number and the string stand out.
        Assert.Equal(
            [new string('P', 5) + "P" + "NN" + "P" + new string('P', 9) + "P" + "PP" + "P" + new string('P', 5) + "P" + "SSS"],
            Kinds("LIMIT 10 RETURNING id ILIKE 'x'"));
    }

    [Fact]
    public void Postgres_dollar_quoted_bodies_are_one_string_token()
    {
        var expected = "KKKKKK" + "P" + new string('S', "$$ DELETE FROM t $$".Length);

        Assert.Equal([expected], KindsWith(SqlDialect.Postgres, "SELECT $$ DELETE FROM t $$"));
        Assert.Equal(
            ["KK" + "P" + "SSSSSS", new string('S', "DELETE FROM t;".Length), "SSSSSS" + "P"],
            KindsWith(SqlDialect.Postgres, "DO $body$", "DELETE FROM t;", "$body$;"));
    }

    [Fact]
    public void Postgres_positional_parameters_are_not_dollar_quotes()
    {
        Assert.Equal(["KKKKK" + new string('P', 7) + "N"], KindsWith(SqlDialect.Postgres, "WHERE id = $1"));
    }

    [Fact]
    public void SQL_Server_keeps_dollar_signs_inside_words()
    {
        // On SQL Server a $ is part of the word around it, never the start of a string.
        Assert.Equal(["KKKKKK" + new string('P', "SELECT $tag$ a_b$ ".Length - 6)], Kinds("SELECT $tag$ a_b$ "));
    }
}
