namespace LeanSQL.Builder.Merge;

/// <summary>
/// Puts the variables of one query into a different one. Equal variables are shared. A different variable with the same name gets a new
/// name at each location that uses it. Pure.
/// </summary>
internal static class MergeVariables
{
    /// <summary>
    /// A text such as @co in a value box is a variable only if the query declares it. After the merge, the text of one query must not
    /// become a variable of the other one.
    /// </summary>
    /// <exception cref="MergeRefused">A name would become a text, or a text would become a variable.</exception>
    public static void Check(MergePair pair)
    {
        var (from, to) = (pair.From, pair.To);
        if (from.Variables.RemovedNames.FirstOrDefault(n => VariableUses.Of(from, n).Count > 0) is { } removed)
            throw new MergeRefused($"{pair.FromTitle} uses {removed}, but its DECLARE is not there now. Add the variable again. If it is a text, " +
                                   "put it in quotes.");

        var own = from.Variables.Names;
        if (to.Variables.Declared.FirstOrDefault(n => !own.Contains(n) && VariableUses.Of(from, n).Count > 0) is { } name)
            throw new MergeRefused($"{pair.FromTitle} uses {name} without a variable, and {pair.ToTitle} has a variable {name}. If it is a text, " +
                                   "put it in quotes. If not, add the variable.");
    }

    /// <summary>Adds the variables of <paramref name="from"/>, a copy that the method can change.</summary>
    public static void Add(Query from, Query to, MergeNotes notes)
    {
        AddSetup(from, to, notes);
        // From the first to the last row. Thus, a value already has the new names of the variables above it when the method compares it.
        foreach (var variable in from.Variables.Items.ToList())
        {
            if (to.Variables.Items.FirstOrDefault(v => Same(v.Name, variable.Name)) is { } other && IsEqual(variable, other))
            {
                notes.Add($"{variable.Name} is the same in both queries, so they share it.");
                continue;
            }
            if (IsTaken(to, variable.Name))
            {
                var old = variable.Name;
                VariableUses.Rename(from, variable, FreeName(from, to, old));
                notes.Add($"{old} has a different type or value there. The new one becomes {variable.Name}.");
            }
            to.Variables.Items.Add(variable.Clone());
        }
    }

    /// <summary>The statements that are kept as written. They stay before the rows of both queries.</summary>
    private static void AddSetup(Query from, Query to, MergeNotes notes)
    {
        var setup = from.Variables.Setup.Trim();
        var there = to.Variables.Setup.Trim();
        if (setup.Length == 0) return;
        if (setup == there)
        {
            notes.Add("The DECLARE and SET statements that are kept as written are the same, so the queries share them.");
            return;
        }
        var leftOut = from.Variables.LeftOutInSetup;
        foreach (var old in from.Variables.SetupNames.Where(n => IsTaken(to, n)).ToList())
        {
            var name = FreeName(from, to, old);
            VariableUses.Rename(from, new QueryVariable { Name = old }, name);
            setup = VariableText.Rename(setup, old, name);
            leftOut = leftOut.Select(n => Same(n, old) ? name : n).ToList();
            notes.Add($"{old} is in both queries. The new one becomes {name}.");
        }
        // A new line, because the last line can end with a comment.
        to.Variables.ChangeSetup(there.Length == 0 ? setup : there + "\n" + setup, to.Variables.LeftOutInSetup.Concat(leftOut));
    }

    private static bool IsEqual(QueryVariable a, QueryVariable b) =>
        Same(a.Type.Trim(), b.Type.Trim()) && a.MarkedValue.Trim() == b.MarkedValue.Trim() && !a.IsValueLeftOut && !b.IsValueLeftOut;

    /// <summary>The query declares the name, or has it as a text.</summary>
    private static bool IsTaken(Query q, string name) => q.Variables.Names.Contains(name) || VariableUses.Of(q, name).Count > 0;

    private static string FreeName(Query from, Query to, string name) => QueryMerge.Free(name, n => IsTaken(from, n) || IsTaken(to, n));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
