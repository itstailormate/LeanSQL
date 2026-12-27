using System.IO;
using System.Text.RegularExpressions;
using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Imports SQL into the builder and writes it again, with a catalog of "schema.table" → columns. The database is Shop.</summary>
internal sealed class ImportCheck(IReadOnlyDictionary<string, IReadOnlyList<BuilderColumn>> catalog)
{
    public Task<IReadOnlyList<BuilderColumn>?> Columns(string database, string schema, string table) =>
        Task.FromResult(catalog.TryGetValue($"{schema}.{table}", out var columns) ? columns : null);

    public async Task<(ImportResult Result, string Sql)> Import(string sql)
    {
        var result = await SqlImport.ImportAsync(sql, "Shop", Columns);
        return (result, SqlGenerator.Generate(result.Query));
    }

    public async Task<Query> Open(string sql) => (await Import(sql)).Result.Query;

    /// <summary>The generated SQL is <paramref name="expected"/>, and a new import of it changes nothing.</summary>
    public async Task<ImportResult> RoundTrip(string sql, string expected)
    {
        var (result, generated) = await Import(sql);
        Assert.Equal(Flat(expected), Flat(generated));
        var (_, again) = await Import(generated);
        Assert.Equal(generated, again);
        return result;
    }

    /// <summary>Returns <paramref name="sql"/>, and makes sure that SQL Server can parse it.</summary>
    public static string Valid(string sql)
    {
        new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
        Assert.True(errors.Count == 0, errors.Count == 0 ? "" : $"{errors[0].Message} (line {errors[0].Line})\n{sql}");
        return sql;
    }

    /// <summary>The SQL with one space in place of all spaces and line ends.</summary>
    public static string Flat(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();
}
