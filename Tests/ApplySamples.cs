using LeanSQL.Builder;

namespace LeanSQL.Tests;

/// <summary>Sources and calls for the APPLY tests.</summary>
internal static class ApplySamples
{
    public static BuilderColumn Col(string name, string type = "int", bool key = false) =>
        new() { Name = name, Type = type, IsPrimaryKey = key };

    public static SourceColumns All(params BuilderColumn[] columns) => SourceColumns.All(columns);

    /// <summary>Adds a table of the database Shop, with the specified alias.</summary>
    public static BuilderTable Table(this QueryBlock block, string name, string alias, params string[] columns)
    {
        var table = block.AddTable("Shop", "dbo", name, columns.Select(c => Col(c)).ToList(), 0, 0);
        block.RenameAlias(table, alias);
        return table;
    }

    /// <summary>Adds a function call that reads one column: name(source.column).</summary>
    public static BuilderTable Apply(this QueryBlock block, string name, string alias, BuilderTable source, string column,
        ApplyKind kind = ApplyKind.Cross, params string[] columns)
    {
        var table = block.AddApply(kind, Call(name, new ColumnRef(source, column)), All(columns.Select(c => Col(c)).ToArray()), 0, 0);
        block.RenameAlias(table, alias);
        return table;
    }

    public static SourceCall Call(string name, ColumnRef column) =>
        new(name, new CallPart[] { new(name + "("), new(column.ToString(), column), new(")") }, Array.Empty<string>());

    /// <summary>Joins two sources on one column of each.</summary>
    public static Join Join(this QueryBlock block, BuilderTable first, BuilderTable second, string column, JoinKind kind = JoinKind.Inner)
    {
        var join = new Join
        {
            First = first,
            Second = second,
            Kind = kind,
            Conditions = { new ColumnCondition { Left = new ColumnRef(second, column), RightColumn = new ColumnRef(first, column) } }
        };
        block.SetJoin(join);
        return join;
    }
}
