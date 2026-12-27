using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LeanSQL.Services.Plans;

/// <summary>
/// Reads the XML showplans of SQL Server (from SET STATISTICS XML / SET SHOWPLAN_XML, or from a .sqlplan file) into
/// <see cref="PlanStatement"/> objects. This has no side effects: no UI and no connection.
/// </summary>
public static class ShowPlan
{
    /// <summary>The column name that SQL Server gives the plan result set.</summary>
    public const string PlanColumn = "Microsoft SQL Server 2005 XML Showplan";

    /// <summary>True if the reader is on a plan result set (STATISTICS XML / SHOWPLAN_XML), not on the rows of the script.</summary>
    public static bool IsPlanResult(System.Data.IDataRecord reader) => reader.FieldCount == 1 && reader.GetName(0) == PlanColumn;

    /// <summary>All statements with a plan in the document. Empty if the document is not a showplan.</summary>
    public static List<PlanStatement> Parse(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (XmlException) { return new List<PlanStatement>(); }
        var root = doc.Root;
        if (root == null || root.Name.LocalName != "ShowPlanXML") return new List<PlanStatement>();

        var statements = new List<PlanStatement>();
        foreach (var stmt in root.Descendants().Where(e => e.Name.LocalName is "StmtSimple" or "StmtCond"))
        {
            // An estimated plan has the query of an IF or WHILE below its Condition.
            if (Child(Child(stmt, "Condition") ?? stmt, "QueryPlan") is not { } plan) continue; // SET, DECLARE …: nothing to draw
            var relOp = Child(plan, "RelOp");
            var rootOp = relOp != null ? ReadOperator(relOp) : null;
            var actual = rootOp != null && rootOp.SelfAndDescendants().Any(o => o.ActualRows != null);
            var cost = Number(stmt, "StatementSubTreeCost") ?? rootOp?.SubtreeCost ?? 0;
            if (rootOp != null) Share(rootOp, cost > 0 ? cost : rootOp.SubtreeCost);

            var grant = Child(plan, "MemoryGrantInfo");
            var times = Child(plan, "QueryTimeStats");
            statements.Add(new PlanStatement
            {
                Text = ((string?)stmt.Attribute("StatementText") ?? "").Trim(),
                IsActual = actual,
                Cost = cost,
                Dop = (int?)Whole(plan, "DegreeOfParallelism"),
                CompileMs = Whole(plan, "CompileTime"),
                CpuMs = times != null ? Whole(times, "CpuTime") : null,
                ElapsedMs = times != null ? Whole(times, "ElapsedTime") : null,
                GrantedKb = grant != null ? Whole(grant, "GrantedMemory") : null,
                UsedKb = grant != null ? Whole(grant, "MaxUsedMemory") : null,
                Root = rootOp,
                MissingIndexes = ReadMissingIndexes(plan),
                Warnings = ReadWarnings(Child(plan, "Warnings")),
                DocumentXml = xml
            });
        }
        return statements;
    }

    private static PlanOperator ReadOperator(XElement relOp)
    {
        long? actualRows = null, executions = null, reads = null;
        if (Child(relOp, "RunTimeInformation") is { } runtime)
        {
            foreach (var thread in runtime.Elements().Where(e => e.Name.LocalName == "RunTimeCountersPerThread"))
            {
                actualRows = (actualRows ?? 0) + (Whole(thread, "ActualRows") ?? 0);
                executions = (executions ?? 0) + (Whole(thread, "ActualExecutions") ?? 0);
                if (Whole(thread, "ActualLogicalReads") is { } r) reads = (reads ?? 0) + r;
            }
        }

        // The estimated rows are for one execution. The inner side of a loop runs 1 + rebinds + rewinds times.
        var perExecution = Number(relOp, "EstimateRows") ?? 0;
        var runs = 1 + (Number(relOp, "EstimateRebinds") ?? 0) + (Number(relOp, "EstimateRewinds") ?? 0);

        var op = new PlanOperator
        {
            NodeId = (int?)Whole(relOp, "NodeId") ?? 0,
            Physical = (string?)relOp.Attribute("PhysicalOp") ?? "?",
            Logical = (string?)relOp.Attribute("LogicalOp") ?? "",
            Object = ReadObject(relOp),
            SubtreeCost = Number(relOp, "EstimatedTotalSubtreeCost") ?? 0,
            EstimatedRows = perExecution * runs,
            ActualRows = actualRows,
            ActualExecutions = executions,
            LogicalReads = reads,
            ExecutionMode = (string?)relOp.Attribute("EstimatedExecutionMode"),
            Parallel = (string?)relOp.Attribute("Parallel") is "1" or "true",
            Warnings = ReadWarnings(Child(relOp, "Warnings"))
        };
        foreach (var child in ChildOperators(relOp)) op.Children.Add(ReadOperator(child));
        return op;
    }

    /// <summary>The RelOps immediately below this RelOp. They are in its operator-specific element, for example Hash/RelOp.</summary>
    private static IEnumerable<XElement> ChildOperators(XElement relOp)
    {
        IEnumerable<XElement> Walk(XElement e)
        {
            foreach (var child in e.Elements())
            {
                if (child.Name.LocalName == "RelOp") yield return child;
                else foreach (var deeper in Walk(child)) yield return deeper;
            }
        }
        return Walk(relOp);
    }

    /// <summary>The first Object below the operator itself (not below its inputs): "Table.Index".</summary>
    private static string? ReadObject(XElement relOp)
    {
        XElement? Find(XElement e)
        {
            foreach (var child in e.Elements())
            {
                if (child.Name.LocalName == "RelOp") continue;
                if (child.Name.LocalName == "Object") return child;
                if (Find(child) is { } found) return found;
            }
            return null;
        }
        if (Find(relOp) is not { } obj) return null;
        var table = Clean((string?)obj.Attribute("Table"));
        var index = Clean((string?)obj.Attribute("Index"));
        if (table == null) return null;
        return index != null ? $"{table}.{index}" : table;
    }

    private static string? Clean(string? name) => name?.Trim('[', ']');

    private static void Share(PlanOperator op, double total)
    {
        op.OwnCost = Math.Max(0, op.SubtreeCost - op.Children.Sum(c => c.SubtreeCost));
        op.CostShare = total > 0 ? Math.Min(1, op.OwnCost / total) : 0;
        foreach (var child in op.Children) Share(child, total);
    }

    private static List<MissingIndex> ReadMissingIndexes(XElement plan)
    {
        var list = new List<MissingIndex>();
        if (Child(plan, "MissingIndexes") is not { } missing) return list;
        foreach (var group in missing.Elements().Where(e => e.Name.LocalName == "MissingIndexGroup"))
        {
            var impact = Number(group, "Impact") ?? 0;
            foreach (var index in group.Elements().Where(e => e.Name.LocalName == "MissingIndex"))
            {
                List<string> Columns(string usage) => index.Elements()
                    .Where(e => e.Name.LocalName == "ColumnGroup" && (string?)e.Attribute("Usage") == usage)
                    .SelectMany(g => g.Elements().Where(c => c.Name.LocalName == "Column"))
                    .Select(c => (string?)c.Attribute("Name") ?? "").Where(n => n.Length > 0).ToList();
                list.Add(new MissingIndex(impact,
                    (string?)index.Attribute("Database") ?? "", (string?)index.Attribute("Schema") ?? "", (string?)index.Attribute("Table") ?? "",
                    Columns("EQUALITY"), Columns("INEQUALITY"), Columns("INCLUDE")));
            }
        }
        return list.OrderByDescending(m => m.Impact).ToList();
    }

    private static List<string> ReadWarnings(XElement? warnings)
    {
        var list = new List<string>();
        if (warnings == null) return list;
        foreach (var a in warnings.Attributes())
            if (a.Name.LocalName == "NoJoinPredicate" && a.Value is "1" or "true") list.Add("no join predicate");
            else if (a.Name.LocalName == "UnmatchedIndexes" && a.Value is "1" or "true") list.Add("an index hint couldn't be used");
        foreach (var e in warnings.Elements())
        {
            var text = e.Name.LocalName switch
            {
                "SpillToTempDb" or "HashSpillDetails" or "SortSpillDetails" or "ExchangeSpillDetails" => "spill to tempdb",
                "ColumnsWithNoStatistics" => "columns without statistics",
                "PlanAffectingConvert" => "implicit conversion" + ((string?)e.Attribute("Expression") is { Length: > 0 } x ? ": " + x : ""),
                "MemoryGrantWarning" => "memory grant: " + ((string?)e.Attribute("GrantWarningKind") ?? "warning"),
                "NoJoinPredicate" => "no join predicate",
                _ => null
            };
            if (text != null && !list.Contains(text)) list.Add(text);
        }
        return list;
    }

    private static XElement? Child(XElement e, string localName) => e.Elements().FirstOrDefault(c => c.Name.LocalName == localName);

    private static double? Number(XElement e, string attribute) =>
        double.TryParse((string?)e.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static long? Whole(XElement e, string attribute) => Number(e, attribute) is { } v ? (long)Math.Round(v) : null;
}
