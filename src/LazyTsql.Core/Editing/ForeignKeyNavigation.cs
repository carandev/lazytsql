using LazyTsql.Core.Execution;
using LazyTsql.Core.Schema;

namespace LazyTsql.Core.Editing;

/// <summary>A row a foreign key value points to: the key, and the SELECT that reads that row.</summary>
public sealed record ForeignKeyTarget(ForeignKey Key, string Sql)
{
    /// <summary>The referenced table and the columns the key joins, as a picker lists it.</summary>
    public string Description => $"{Key.ToSchema}.{Key.ToTable} ({string.Join(", ", Key.Columns.Select(column => $"{column.From} → {column.To}"))})";
}

/// <summary>
/// Follows a result cell to the row its foreign key references, like DataGrip's navigation: the cell's column must be
/// read from a table whose foreign key includes it, and the key's other columns, for a composite key, must be in the
/// result too.
/// </summary>
public static class ForeignKeyNavigation
{
    /// <summary>
    /// The source column of <paramref name="column"/> and the database its table is in, or a reason the cell cannot be
    /// followed. <paramref name="database"/> is the database the query ran in.
    /// </summary>
    public static (SourceColumn Column, string Database)? Source(
        ResultSet set, IReadOnlyList<SourceColumn> source, int column, string database, out string? problem)
    {
        var visible = Visible(set, source, out problem);
        if (visible is null) return null;
        var sourceColumn = visible[column];
        if (sourceColumn.Table is null || sourceColumn.Column is null)
        {
            problem = $"{set.Columns[column].Name} is computed by the query, not read from a table.";
            return null;
        }

        return (sourceColumn, sourceColumn.Database ?? database);
    }

    /// <summary>
    /// Every foreign key of <paramref name="foreignKeys"/> (those of the column's database) that the cell's column takes
    /// part in, with the SELECT for the referenced row. Empty, with <paramref name="problem"/> set, when there is none
    /// to follow.
    /// </summary>
    public static IReadOnlyList<ForeignKeyTarget> Targets(
        ResultSet set,
        IReadOnlyList<SourceColumn> source,
        int row,
        int column,
        string database,
        IReadOnlyList<ForeignKey> foreignKeys,
        SqlDialect dialect,
        out string? problem)
    {
        if (Source(set, source, column, database, out problem) is not var (selected, tableDatabase)) return [];
        var visible = Visible(set, source, out _)!;
        var comparison = dialect.Provider == DatabaseProvider.Postgres ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var schema = selected.Schema ?? dialect.DefaultSchema;
        var name = set.Columns[column].Name;

        bool SameTable(SourceColumn other) => other.Table == selected.Table && other.Schema == selected.Schema && other.Database == selected.Database;

        var keys = foreignKeys
            .Where(key => key.FromSchema.Equals(schema, comparison) && key.FromTable.Equals(selected.Table, comparison))
            .Where(key => key.Columns.Any(part => part.From.Equals(selected.Column, comparison)))
            .ToList();
        if (keys.Count == 0)
        {
            problem = $"{name} is not part of a foreign key of {schema}.{selected.Table}.";
            return [];
        }

        var targets = new List<ForeignKeyTarget>();
        string? firstProblem = null;
        foreach (var key in keys)
        {
            var conditions = new List<string>();
            string? keyProblem = null;
            foreach (var part in key.Columns)
            {
                // The selected cell answers for its own column, so a table read twice still follows the row it is on.
                var index = part.From.Equals(selected.Column, comparison)
                    ? column
                    : visible.FindIndex(other => SameTable(other) && part.From.Equals(other.Column, comparison));
                if (index < 0)
                {
                    keyProblem = $"add {part.From} to the query: it is part of the foreign key to {key.ToSchema}.{key.ToTable}.";
                    break;
                }

                var value = set.Rows[row][index];
                var typeName = visible[index].TypeName;
                if (value is null or DBNull)
                {
                    keyProblem = $"{set.Columns[index].Name} is NULL, so it references no row of {key.ToSchema}.{key.ToTable}.";
                    break;
                }

                if (!SqlValue.IsSupported(typeName, dialect))
                {
                    keyProblem = $"lazytsql cannot write {SqlValue.BaseType(typeName)} values to look up {key.ToSchema}.{key.ToTable}.";
                    break;
                }

                conditions.Add($"{SqlValue.Quote(part.To, dialect)} = {SqlValue.Literal(value, typeName, dialect)}");
            }

            if (keyProblem is not null)
            {
                firstProblem ??= keyProblem;
                continue;
            }

            // Postgres has no cross-database name; SQL Server keeps the database, as the edits do.
            var table = dialect.Provider == DatabaseProvider.Postgres
                ? $"{SqlValue.Quote(key.ToSchema, dialect)}.{SqlValue.Quote(key.ToTable, dialect)}"
                : $"{SqlValue.Quote(tableDatabase, dialect)}.{SqlValue.Quote(key.ToSchema, dialect)}.{SqlValue.Quote(key.ToTable, dialect)}";
            targets.Add(new ForeignKeyTarget(key, $"SELECT * FROM {table} WHERE {string.Join(" AND ", conditions)};"));
        }

        problem = targets.Count == 0 ? $"Cannot follow {name}: {firstProblem}" : null;
        return targets;
    }

    private static List<SourceColumn>? Visible(ResultSet set, IReadOnlyList<SourceColumn> source, out string? problem)
    {
        var visible = source.Where(column => !column.IsHidden).ToList();
        if (visible.Count != set.Columns.Count || visible.Where((column, i) => (column.Name ?? string.Empty) != set.Columns[i].Name).Any())
        {
            problem = "The query's columns changed since it ran. Run it again to follow a foreign key.";
            return null;
        }

        problem = null;
        return visible;
    }
}
