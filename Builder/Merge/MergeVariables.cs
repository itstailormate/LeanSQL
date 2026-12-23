namespace LeanSQL.Builder.Merge;

/// <summary>
/// Puts the variables of one query into a different one. Equal variables are shared. A different variable with the same name gets a new
/// name at each location that uses it. Pure.
/// </summary>
internal sealed class MergeVariables
{
    private readonly Query _from; // a copy, thus it can get the new names
    private readonly Query _to;   // this does not change
    private readonly MergeNotes _notes;
    private readonly VariableList _merged = new();

    private MergeVariables(Query from, Query to, MergeNotes notes)
    {
        (_from, _to, _notes) = (from, to, notes);
        _merged.CopyFrom(to.Variables);
    }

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

    /// <summary>
    /// The variables of both queries. <paramref name="from"/> is a copy that gets the new names. <paramref name="to"/> does not change.
    /// </summary>
    public static VariableList Merge(Query from, Query to, MergeNotes notes)
    {
        var merge = new MergeVariables(from, to, notes);
        merge.AddSetup();
        merge.AddRows();
        return merge._merged;
    }

    private void AddRows()
    {
        // From the first to the last row. Thus, a value already has the new names of the variables above it when the method compares it.
        foreach (var variable in _from.Variables.Items.ToList())
        {
            if (_merged.Items.FirstOrDefault(v => v.Name.IsSameName(variable.Name)) is { } other && IsEqual(variable, other))
            {
                _notes.Add($"{variable.Name} is the same in both queries, so they share it.");
                continue;
            }
            if (IsTaken(variable.Name))
            {
                var old = variable.Name;
                VariableUses.Rename(_from, variable, FreeName(old));
                _notes.Add($"{old} has a different type or value there. The new one becomes {variable.Name}.");
            }
            _merged.Items.Add(variable.Clone());
        }
    }

    /// <summary>The statements that are kept as written. They stay before the rows of both queries.</summary>
    private void AddSetup()
    {
        var setup = _from.Variables.Setup.Trim();
        var there = _merged.Setup.Trim();
        if (setup.Length == 0) return;
        if (setup == there)
        {
            _notes.Add("The DECLARE and SET statements that are kept as written are the same, so the queries share them.");
            return;
        }
        var leftOut = _from.Variables.LeftOutInSetup;
        foreach (var old in _from.Variables.SetupNames.Where(IsTaken).ToList())
        {
            var name = FreeName(old);
            VariableUses.Rename(_from, new QueryVariable { Name = old }, name);
            setup = VariableText.Rename(setup, old, name);
            leftOut = leftOut.Select(n => n.IsSameName(old) ? name : n).ToList();
            _notes.Add($"{old} is in both queries. The new one becomes {name}.");
        }
        // A new line, because the last line can end with a comment.
        _merged.ChangeSetup(there.Length == 0 ? setup : there + "\n" + setup, _merged.LeftOutInSetup.Concat(leftOut));
    }

    /// <summary>The merged query declares the name, or the target has it as a text.</summary>
    private bool IsTaken(string name) => _merged.Names.Contains(name) || VariableUses.Of(_to, name).Count > 0;

    private string FreeName(string name) =>
        NameText.Free(name, n => IsTaken(n) || _from.Variables.Names.Contains(n) || VariableUses.Of(_from, n).Count > 0);

    private static bool IsEqual(QueryVariable a, QueryVariable b) =>
        a.Type.Trim().IsSameName(b.Type.Trim()) && a.MarkedValue.Trim() == b.MarkedValue.Trim() && !a.IsValueLeftOut && !b.IsValueLeftOut;
}
