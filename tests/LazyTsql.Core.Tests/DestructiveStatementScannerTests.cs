using LazyTsql.Core.Execution;

namespace LazyTsql.Core.Tests;

public class DestructiveStatementScannerTests
{
    [Fact]
    public void Delete_without_where_is_flagged()
    {
        var found = DestructiveStatementScanner.FindUnsafeStatements("DELETE FROM Orders;");

        var statement = Assert.Single(found);
        Assert.Equal("DELETE", statement.Verb);
        Assert.Equal(1, statement.Line);
    }

    [Fact]
    public void Update_without_where_is_flagged()
    {
        var found = DestructiveStatementScanner.FindUnsafeStatements("UPDATE Orders SET Status = 'x'");

        var statement = Assert.Single(found);
        Assert.Equal("UPDATE", statement.Verb);
    }

    [Fact]
    public void Delete_with_where_is_safe()
    {
        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements("DELETE FROM Orders WHERE Id = 1;"));
    }

    [Fact]
    public void Update_with_where_is_safe()
    {
        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements("UPDATE Orders SET Status = 'x' WHERE Id = 1;"));
    }

    [Fact]
    public void Where_only_inside_a_subquery_does_not_count()
    {
        var sql = "DELETE FROM Orders WHERE Id IN (SELECT Id FROM Cancelled)";
        // Top-level WHERE is present even though the subquery also filters, so this one is safe.
        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements(sql));

        var unsafeSql = "DELETE FROM Orders WHERE CustomerId IN (SELECT Id FROM Customers WHERE Active = 1)";
        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements(unsafeSql));
    }

    [Fact]
    public void Select_and_insert_are_never_flagged()
    {
        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements("SELECT * FROM Orders; INSERT INTO Orders VALUES (1);"));
    }

    [Fact]
    public void Where_keyword_inside_a_string_or_comment_does_not_count()
    {
        var found = DestructiveStatementScanner.FindUnsafeStatements("DELETE FROM Orders -- WHERE used to be here\n");
        Assert.Single(found);

        var withString = DestructiveStatementScanner.FindUnsafeStatements("UPDATE Orders SET Note = 'no WHERE clause needed'");
        Assert.Single(withString);
    }

    [Fact]
    public void Each_statement_is_checked_independently()
    {
        var sql = "DELETE FROM A WHERE Id = 1; DELETE FROM B;";

        var found = DestructiveStatementScanner.FindUnsafeStatements(sql);

        var statement = Assert.Single(found);
        Assert.Equal("DELETE", statement.Verb);
    }

    [Fact]
    public void Batches_separated_by_go_are_checked_independently()
    {
        var sql = "DELETE FROM A WHERE Id = 1\nGO\nDELETE FROM B\nGO\n";

        var found = DestructiveStatementScanner.FindUnsafeStatements(sql);

        var statement = Assert.Single(found);
        Assert.Equal("DELETE", statement.Verb);
        Assert.Equal(3, statement.Line);
    }

    [Fact]
    public void Update_statistics_is_not_flagged()
    {
        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements("UPDATE STATISTICS Orders"));
    }

    [Fact]
    public void FindUnsafeStatements_without_a_dialect_is_SQL_Server()
    {
        Assert.Equal("DELETE", Assert.Single(DestructiveStatementScanner.FindUnsafeStatements("DELETE FROM Orders;")).Verb);
        Assert.Equal("DELETE", Assert.Single(DestructiveStatementScanner.FindUnsafeStatements("DELETE FROM Orders;", SqlDialect.SqlServer)).Verb);
    }

    [Fact]
    public void Postgres_skips_a_dollar_quoted_body_where_SQL_Server_reads_statements()
    {
        var sql = "SELECT 1; $body$; DELETE FROM Orders; $body$\nSELECT 2;";

        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements(sql, SqlDialect.Postgres));
        Assert.Equal("DELETE", Assert.Single(DestructiveStatementScanner.FindUnsafeStatements(sql)).Verb);
    }

    [Fact]
    public void Postgres_reads_a_GO_line_inside_a_dollar_quoted_body_as_text()
    {
        var sql = "CREATE FUNCTION f() RETURNS void AS $$\nGO\nDELETE FROM Orders;\n$$ LANGUAGE sql;";

        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements(sql, SqlDialect.Postgres));

        var statement = Assert.Single(DestructiveStatementScanner.FindUnsafeStatements(sql));
        Assert.Equal(3, statement.Line);
    }

    [Fact]
    public void A_quoted_identifier_named_delete_is_not_a_verb_in_either_dialect()
    {
        var sql = "SELECT 1;\n\"delete\";";

        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements(sql, SqlDialect.Postgres));
        Assert.Empty(DestructiveStatementScanner.FindUnsafeStatements(sql));
    }
}
