using LeanSQL.Services.Plans;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Performance Analyzer: the read of plans, findings, and STATISTICS IO / TIME messages.</summary>
public class PerformanceAnalyzerTests
{
    // A shortened actual plan: Hash Match (join) over a Clustered Index Scan (the expensive input) and an Index Seek.
    private const string Plan = """
        <?xml version="1.0" encoding="utf-16"?>
        <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.564">
          <BatchSequence><Batch><Statements>
            <StmtSimple StatementText="SELECT o.ID, l.Amount FROM dbo.Orders o JOIN dbo.OrderLine l ON l.OrderID = o.ID" StatementSubTreeCost="10">
              <QueryPlan DegreeOfParallelism="4" CompileTime="12">
                <MissingIndexes>
                  <MissingIndexGroup Impact="71.5">
                    <MissingIndex Database="[Shop]" Schema="[dbo]" Table="[OrderLine]">
                      <ColumnGroup Usage="EQUALITY"><Column Name="[OrderID]" ColumnId="2" /></ColumnGroup>
                      <ColumnGroup Usage="INCLUDE"><Column Name="[Amount]" ColumnId="3" /></ColumnGroup>
                    </MissingIndex>
                  </MissingIndexGroup>
                </MissingIndexes>
                <MemoryGrantInfo GrantedMemory="2048" MaxUsedMemory="512" />
                <QueryTimeStats CpuTime="6100" ElapsedTime="4600" />
                <RelOp NodeId="0" PhysicalOp="Hash Match" LogicalOp="Inner Join" EstimateRows="9100" EstimatedTotalSubtreeCost="10">
                  <Warnings><HashSpillDetails /></Warnings>
                  <RunTimeInformation>
                    <RunTimeCountersPerThread Thread="1" ActualRows="800000" ActualExecutions="1" />
                    <RunTimeCountersPerThread Thread="2" ActualRows="804388" ActualExecutions="1" />
                  </RunTimeInformation>
                  <Hash>
                    <RelOp NodeId="1" PhysicalOp="Index Seek" LogicalOp="Index Seek" EstimateRows="2100000" EstimatedTotalSubtreeCost="1">
                      <RunTimeInformation><RunTimeCountersPerThread Thread="1" ActualRows="2100000" ActualExecutions="1" /></RunTimeInformation>
                      <IndexScan><Object Database="[Shop]" Schema="[dbo]" Table="[Orders]" Index="[IX_OrderDate]" /></IndexScan>
                    </RelOp>
                    <RelOp NodeId="2" PhysicalOp="Clustered Index Scan" LogicalOp="Clustered Index Scan" EstimateRows="41200000" EstimatedTotalSubtreeCost="6">
                      <RunTimeInformation><RunTimeCountersPerThread Thread="1" ActualRows="41200000" ActualExecutions="1" ActualLogicalReads="512000" /></RunTimeInformation>
                      <IndexScan><Object Database="[Shop]" Schema="[dbo]" Table="[OrderLine]" Index="[PK_OrderLine]" /></IndexScan>
                    </RelOp>
                  </Hash>
                </RelOp>
              </QueryPlan>
            </StmtSimple>
            <StmtSimple StatementText="SET NOCOUNT ON" />
          </Statements></Batch></BatchSequence>
        </ShowPlanXML>
        """;

    [Fact]
    public void Reads_statements_operators_and_their_costs()
    {
        var statement = Assert.Single(ShowPlan.Parse(Plan)); // the SET has no plan
        Assert.True(statement.IsActual);
        Assert.Equal(4, statement.Dop!.Value);
        Assert.Equal(512L, statement.UsedKb!.Value);
        Assert.Equal(6100L, statement.CpuMs!.Value);

        var root = statement.Root!;
        Assert.Equal("Hash Match", root.Physical);
        Assert.Equal(1_604_388L, root.ActualRows!.Value); // added for all threads
        Assert.Equal(2, root.Children.Count);
        Assert.Equal(3.0, root.OwnCost, 3);          // 10 − 1 − 6
        Assert.Equal(0.3, root.CostShare, 3);

        var scan = root.Children[1];
        Assert.Equal("OrderLine.PK_OrderLine", scan.Object);
        Assert.Equal(0.6, scan.CostShare, 3);
        Assert.Equal(512_000L, scan.LogicalReads!.Value);
        Assert.Contains("spill to tempdb", root.Warnings);
    }

    [Fact]
    public void Finds_the_expensive_operator_the_misestimate_and_the_warning()
    {
        var findings = ShowPlan.Parse(Plan)[0].Findings;
        Assert.Contains(findings, f => f.Kind == FindingKind.Cost && f.Text.StartsWith("60") && f.Operator!.Physical == "Clustered Index Scan");
        Assert.Contains(findings, f => f.Kind == FindingKind.Estimate && f.Operator!.Physical == "Hash Match"); // 9,100 compared with 1.6 M
        Assert.Contains(findings, f => f.Kind == FindingKind.Warning && f.Text.Contains("Spill to tempdb"));
    }

    [Fact]
    public void Writes_the_missing_index()
    {
        var index = Assert.Single(ShowPlan.Parse(Plan)[0].MissingIndexes);
        Assert.Equal(71.5, index.Impact);
        Assert.Equal("dbo.OrderLine (OrderID) INCLUDE (Amount)", index.Describe());
        Assert.Equal("CREATE NONCLUSTERED INDEX [IX_OrderLine_OrderID]\nON [Shop].[dbo].[OrderLine] ([OrderID])\nINCLUDE ([Amount]);", index.CreateStatement());
    }

    [Fact]
    public void A_bracket_in_a_name_is_doubled_in_the_CREATE_INDEX()
    {
        var index = new MissingIndex(50, "[Shop]", "[dbo]", "[Order]]Line]", new[] { "[Order]]Id]" }, Array.Empty<string>(), Array.Empty<string>());
        Assert.Equal("CREATE NONCLUSTERED INDEX [IX_Order]]Line_Order]]Id]\nON [Shop].[dbo].[Order]]Line] ([Order]]Id]);", index.CreateStatement());
    }

    /// <summary>An estimated plan has the query of an IF or WHILE in its own element. An actual plan has it as a usual statement.</summary>
    [Fact]
    public void The_condition_of_an_IF_has_a_plan()
    {
        var plans = ShowPlan.Parse("""
            <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements>
              <StmtCond StatementText="IF EXISTS (SELECT 1 FROM dbo.Orders)" StatementSubTreeCost="3">
                <Condition><QueryPlan><RelOp NodeId="0" PhysicalOp="Table Scan" EstimatedTotalSubtreeCost="3" /></QueryPlan></Condition>
                <Then><Statements>
                  <StmtSimple StatementText="SELECT 1"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" /></QueryPlan></StmtSimple>
                </Statements></Then>
              </StmtCond>
              <StmtCond StatementText="IF @i = 1"><Condition /></StmtCond>
            </Statements></Batch></BatchSequence></ShowPlanXML>
            """);
        Assert.Equal(new[] { "IF EXISTS (SELECT 1 FROM dbo.Orders)", "SELECT 1" }, plans.Select(p => p.Text));
        Assert.Equal(3, plans[0].Cost);
        Assert.Equal("Table Scan", plans[0].Root!.Physical);
    }

    [Fact]
    public void Each_column_of_the_reads_sorts_by_the_number_that_it_shows()
    {
        var table = new TableReads("Orders", 1, 20, 300, 4_000, 50_000);
        foreach (var column in LeanSQL.Views.Performance.ReadsTimeView.Columns.Where(c => c.Title != "Table"))
            Assert.Equal(column.Text(table), PlanFormat.Number(Convert.ToDouble(column.Key(table))));
    }

    [Theory]
    [InlineData(1.2, "0:01.2")]
    [InlineData(300, "5:00.0")]
    [InlineData(3_900, "1:05:00")]
    [InlineData(90_000, "25:00:00")]
    public void The_time_of_a_run_keeps_its_hours(double seconds, string text) => Assert.Equal(text, PlanFormat.Time(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Something_that_isnt_a_plan_gives_nothing()
    {
        Assert.Empty(ShowPlan.Parse("<html />"));
        Assert.Empty(ShowPlan.Parse("not xml"));
    }

    [Fact]
    public void Sums_statistics_io_and_time_messages()
    {
        var io = IoStatistics.Parse(new[]
        {
            "SQL Server parse and compile time: \n   CPU time = 15 ms, elapsed time = 21 ms.",
            "Table 'OrderLine'. Scan count 5, logical reads 512000, physical reads 3, page server reads 0, read-ahead reads 9000, page server read-ahead reads 0, lob logical reads 0, lob physical reads 0.",
            "Table 'Orders'. Scan count 1, logical reads 1200, physical reads 0, page server reads 0, read-ahead reads 0, page server read-ahead reads 0, lob logical reads 0.",
            "Table 'Orders'. Scan count 1, logical reads 300, physical reads 0, read-ahead reads 0, lob logical reads 0.",
            " SQL Server Execution Times:\n   CPU time = 6100 ms,  elapsed time = 4600 ms."
        });
        Assert.Equal(new[] { "OrderLine", "Orders" }, io.Tables.Select(t => t.Table));
        Assert.Equal(1500L, io.Tables[1].LogicalReads);
        Assert.Equal(2L, io.Tables[1].Scans);
        Assert.Equal(9000L, io.Tables[0].ReadAheadReads);
        Assert.Equal(6100L, io.CpuMs);
        Assert.Equal(15L, io.CompileCpuMs);
    }

    [Fact]
    public void Row_counts_read_short()
    {
        Assert.Equal("18,204", PlanFormat.Rows(18_204));
        Assert.Equal("1.6 M", PlanFormat.Rows(1_604_388));
        Assert.Equal("2.1 bn", PlanFormat.Rows(2_100_000_000));
    }

    [Fact]
    public void Plan_layout_reads_right_to_left_with_parents_level_with_their_first_input()
    {
        var root = ShowPlan.Parse(Plan)[0].Root!;
        var places = LeanSQL.Views.Performance.PlanLayout.Arrange(root, _ => 80, boxWidth: 100, columnGap: 50, rowGap: 20, margin: 10);
        var (seek, scan) = (root.Children[0], root.Children[1]);
        Assert.Equal(10.0, places[root].X);
        Assert.Equal(160.0, places[seek].X);          // next column: 10 + 100 + 50
        Assert.Equal(places[seek].Y, places[root].Y); // at the same level as its first input
        Assert.Equal(places[seek].Y + 100, places[scan].Y); // stacked: height 80 + gap 20
    }
}
