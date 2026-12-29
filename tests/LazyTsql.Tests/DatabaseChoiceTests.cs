using LazyTsql.Core;
using LazyTsql.Tui;

namespace LazyTsql.Tests;

public class DatabaseChoiceTests
{
    [Fact]
    public void Starts_on_the_first_user_database_when_connected_to_master()
    {
        string[] databases = ["master", "model", "msdb", "Sales", "tempdb", "Zoo"];
        Assert.Equal(3, DatabaseChoice.DefaultIndex(databases, "master", DatabaseProvider.SqlServer));
    }

    [Fact]
    public void Keeps_a_login_default_database_that_is_not_a_system_one()
    {
        string[] databases = ["master", "Sales", "Zoo"];
        Assert.Equal(2, DatabaseChoice.DefaultIndex(databases, "Zoo", DatabaseProvider.SqlServer));
    }

    [Fact]
    public void Falls_back_to_the_current_database_when_every_one_is_a_system_one()
    {
        string[] databases = ["master", "model", "msdb", "tempdb"];
        Assert.Equal(2, DatabaseChoice.DefaultIndex(databases, "msdb", DatabaseProvider.SqlServer));
    }

    [Fact]
    public void Postgres_skips_the_postgres_database()
    {
        string[] databases = ["app", "postgres"];
        Assert.Equal(0, DatabaseChoice.DefaultIndex(databases, "postgres", DatabaseProvider.Postgres));
        Assert.True(DatabaseChoice.IsSystem("postgres", DatabaseProvider.Postgres));
        Assert.False(DatabaseChoice.IsSystem("master", DatabaseProvider.Postgres));
    }

    [Fact]
    public void Save_query_offers_only_the_choices_there_are()
    {
        Assert.Equal([SaveQueryScope.All], SaveQueryDialog.Choices(null, null, "Whole query").Select(c => c.Scope));
        var all = SaveQueryDialog.Choices(12, "\n  SELECT * FROM t;\nGO", "Whole console");
        Assert.Equal([SaveQueryScope.Selection, SaveQueryScope.LastRun, SaveQueryScope.All], all.Select(c => c.Scope));
        Assert.Equal("Last run (22 chars)", all[1].Label);
        Assert.Equal("SELECT * FROM t;", SaveQueryDialog.Preview("\n  SELECT * FROM t;\nGO"));
    }
}
