using System.Globalization;
using System.IO;

namespace LeanSQL.Services.Analysis;

/// <summary>
/// The CSV exports of the database analysis window, through
/// <see cref="ResultText.WriteCsv(TextWriter, IReadOnlyList{string}, IEnumerable{string?[]}, char)"/>.
/// </summary>
public static class AnalysisExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private static string N(long v) => v.ToString(Inv);
    private static string B(bool v) => v ? "1" : "0";

    /// <summary>One row for each column. The columns and their sequence are the same as in the column query (CatalogSql.OpenQuery).</summary>
    public static void ColumnRows(TextWriter w, DatabasePicture p, char separator)
    {
        string[] headers = ["table_schema", "table_name", "app_prefix", "ordinal_position", "column_name", "data_type", "max_length",
            "is_nullable", "in_pk_or_unique_index", "row_count"];
        var rows = p.Tables
            .OrderBy(t => t.Prefix, Names).ThenBy(t => t.Name, Names).ThenBy(t => t.Schema, Names)
            .SelectMany(t => t.Columns.OrderBy(c => c.Ordinal).Select(c => new string?[]
            {
                t.Schema, t.Name, t.Prefix, N(c.Ordinal), c.Name, c.DataType, N(c.MaxLength), B(c.Nullable), B(c.InKey), N(t.Rows),
            }));
        ResultText.WriteCsv(w, headers, rows, separator);
    }

    /// <summary>The tables list of the Overview, in the given sequence (as filtered and sorted on the screen).</summary>
    public static void TableSummary(TextWriter w, IReadOnlyList<TableLine> lines, char separator)
    {
        string[] headers = ["table", "group", "rows", "columns", "declared_width_bytes", "max_columns", "used_kb", "reserved_kb",
            "kb_per_row", "has_key"];
        ResultText.WriteCsv(w, headers, lines.Select(l => new string?[]
        {
            l.Table.FullName, l.Group, N(l.Table.Rows), N(l.Columns), N(l.Width), N(l.MaxColumns), N(l.Table.UsedKb),
            N(l.Table.ReservedKb), l.KbPerRow?.ToString("0.###", Inv), B(l.Table.HasKey),
        }), separator);
    }

    /// <summary>Real foreign keys (by child table, then by name). If guessing is on, the guessed links with their score follow.</summary>
    public static void Relationships(TextWriter w, DatabasePicture p, IReadOnlyList<GuessedLink>? guessed, char separator)
    {
        string[] headers = ["child_table", "child_columns", "parent_table", "parent_columns", "name", "flags", "guessed_score"];
        string Name(int id) => p.Table(id)?.FullName ?? $"#{id}";

        var real = p.ForeignKeys
            .OrderBy(f => Name(f.ChildId), Names).ThenBy(f => f.Name, Names)
            .Select(f => new string?[]
            {
                Name(f.ChildId), RelationshipFlags.ColumnNames(p, f.ChildId, f.Columns.Select(c => c.Child)),
                Name(f.ParentId), RelationshipFlags.ColumnNames(p, f.ParentId, f.Columns.Select(c => c.Parent)),
                f.Name, RelationshipFlags.Describe(p, f), null,
            });

        var guesses = (guessed ?? Array.Empty<GuessedLink>())
            .OrderBy(g => Name(g.ChildId), Names).ThenByDescending(g => g.Score)
            .Select(g => new string?[]
            {
                Name(g.ChildId), RelationshipFlags.ColumnNames(p, g.ChildId, [g.ChildColumn]),
                Name(g.ParentId), RelationshipFlags.ColumnNames(p, g.ParentId, [g.ParentColumn]),
                null, "guessed", N(g.Score),
            });

        ResultText.WriteCsv(w, headers, real.Concat(guesses), separator);
    }
}
