using LazyTsql.Core.Editing;
using LazyTsql.Core.Execution;
using LazyTsql.Core.Schema;

namespace LazyTsql.Core.Tests;

public class ForeignKeyNavigationTests
{
    // SELECT o.id, o.customer_id, o.region, o.country, UPPER(o.note) AS up FROM sales.orders o
    private static ResultSet Orders() => new(
        [new("id", "int"), new("customer_id", "int"), new("region", "nvarchar"), new("country", "char"), new("up", "nvarchar")],
        [[10, 7, "Andes", "CO", "X"], [11, null, "Andes", "CO", "Y"]],
        IsTruncated: false);

    private static IReadOnlyList<SourceColumn> OrdersSource() =>
    [
        new("id", false, null, "sales", "orders", "id", true, false, "int"),
        new("customer_id", false, null, "sales", "orders", "customer_id", false, true, "int"),
        new("region", false, null, "sales", "orders", "region", false, true, "nvarchar(20)"),
        new("country", false, null, "sales", "orders", "country", false, true, "char(2)"),
        new("up", false, null, null, null, null, false, false, "nvarchar(20)"),
    ];

    private static readonly ForeignKey ToCustomers = new("sales", "orders", "dbo", "customers", [new KeyColumn("customer_id", "id")]);
    private static readonly ForeignKey ToRegions = new("sales", "orders", "geo", "regions", [new KeyColumn("country", "country_code"), new KeyColumn("region", "name")]);
    private static readonly ForeignKey ToCountries = new("sales", "orders", "geo", "countries", [new KeyColumn("country", "code")]);

    private static IReadOnlyList<ForeignKeyTarget> Follow(int row, int column, out string? problem, SqlDialect? dialect = null, IReadOnlyList<SourceColumn>? source = null) =>
        ForeignKeyNavigation.Targets(Orders(), source ?? OrdersSource(), row, column, "shop", [ToCustomers, ToRegions, ToCountries], dialect ?? SqlDialect.SqlServer, out problem);

    [Fact]
    public void A_foreign_key_cell_selects_the_referenced_row_in_the_same_database()
    {
        var target = Assert.Single(Follow(0, 1, out var problem));
        Assert.Null(problem);
        Assert.Equal("SELECT * FROM [shop].[dbo].[customers] WHERE [id] = 7;", target.Sql);
        Assert.Equal("dbo.customers (customer_id → id)", target.Description);
    }

    [Fact]
    public void A_column_in_several_keys_offers_each_and_a_composite_key_reads_its_other_columns_from_the_row()
    {
        var targets = Follow(0, 3, out _);
        Assert.Equal(2, targets.Count);
        Assert.Equal("SELECT * FROM [shop].[geo].[regions] WHERE [country_code] = 'CO' AND [name] = N'Andes';", targets[0].Sql);
        Assert.Equal("SELECT * FROM [shop].[geo].[countries] WHERE [code] = 'CO';", targets[1].Sql);
    }

    [Fact]
    public void Postgres_names_the_table_without_a_database()
    {
        var target = Assert.Single(Follow(0, 1, out _, SqlDialect.Postgres));
        Assert.Equal("SELECT * FROM \"dbo\".\"customers\" WHERE \"id\" = 7;", target.Sql);
    }

    [Fact]
    public void Cells_that_reference_nothing_say_why()
    {
        Assert.Empty(Follow(1, 1, out var nullValue));
        Assert.Equal("Cannot follow customer_id: customer_id is NULL, so it references no row of dbo.customers.", nullValue);

        Assert.Empty(Follow(0, 0, out var notAKey));
        Assert.Equal("id is not part of a foreign key of sales.orders.", notAKey);

        Assert.Empty(Follow(0, 4, out var computed));
        Assert.Equal("up is computed by the query, not read from a table.", computed);
    }

    [Fact]
    public void A_composite_key_missing_a_column_from_the_result_asks_for_it()
    {
        // SELECT o.id, o.customer_id, o.region, o.country — but region read from another table.
        var source = OrdersSource().ToList();
        source[2] = source[2] with { Table = "branches" };
        var targets = Follow(0, 3, out var problem, source: source);
        Assert.Equal("geo.countries", $"{Assert.Single(targets).Key.ToSchema}.{targets[0].Key.ToTable}");
        Assert.Null(problem);

        source[3] = source[3] with { Column = "country" };
        var onlyRegions = ForeignKeyNavigation.Targets(Orders(), source, 0, 3, "shop", [ToRegions], SqlDialect.SqlServer, out problem);
        Assert.Empty(onlyRegions);
        Assert.Equal("Cannot follow country: add region to the query: it is part of the foreign key to geo.regions.", problem);
    }

    [Fact]
    public void A_table_in_another_database_is_looked_up_there()
    {
        var source = OrdersSource().Select(column => column with { Database = column.Table is null ? null : "archive" }).ToList();
        Assert.Equal("archive", ForeignKeyNavigation.Source(Orders(), source, 1, "shop", out _)?.Database);
        var target = Assert.Single(Follow(0, 1, out _, source: source));
        Assert.Equal("SELECT * FROM [archive].[dbo].[customers] WHERE [id] = 7;", target.Sql);
    }

    [Fact]
    public void Results_whose_columns_changed_cannot_be_followed()
    {
        Assert.Empty(Follow(0, 1, out var problem, source: OrdersSource().Take(3).ToList()));
        Assert.Equal("The query's columns changed since it ran. Run it again to follow a foreign key.", problem);
    }
}
