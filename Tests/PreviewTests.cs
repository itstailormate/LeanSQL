using LeanSQL.Builder;
using LeanSQL.Services.Plans;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The previews of Visual Query: SQL Server limits the rows, so that the SQL does not change.</summary>
public class PreviewTests
{
    [Fact]
    public void The_preview_mode_limits_the_rows_and_removes_the_limit_after_the_run()
    {
        var (on, off) = RunMode.Preview.SetOptions();
        Assert.Equal("SET ROWCOUNT 100;", Assert.Single(on));
        Assert.Equal("SET ROWCOUNT 0;", Assert.Single(off));
    }

    [Fact]
    public void A_preview_is_a_plain_run_without_a_plan_or_a_menu_entry()
    {
        Assert.False(RunMode.Preview.WantsPlan());
        Assert.False(RunMode.Preview.ShowsStatistics());
        Assert.DoesNotContain(RunModes.Choices, c => c.Mode == RunMode.Preview);
    }

    [Theory]
    [InlineData(RunMode.Analyzer)]
    [InlineData(RunMode.Detailed)]
    [InlineData(RunMode.EstimatedPlan)]
    public void The_analyzer_modes_still_want_a_plan(RunMode mode) => Assert.True(mode.WantsPlan());

    [Fact]
    public void A_block_uses_the_default_top_until_it_has_its_own()
    {
        var q = new Query();
        var own = q.AddCte();
        own.TopValue = "5";
        q.DefaultTop = "250";
        Assert.Equal("250", q.Parts[0].TopValue);
        Assert.Equal("250", q.AddCte().TopValue);
        Assert.Equal("5", own.TopValue);
        Assert.False(q.Parts[0].UseTop);
    }

    [Theory]
    [InlineData(250, 250)]
    [InlineData(0, 1)]
    [InlineData(int.MaxValue, LeanSQL.Services.AppSettings.MaxDefaultTop)]
    public void The_default_top_setting_stays_in_its_range(int value, int saved) =>
        Assert.Equal(saved, new LeanSQL.Services.AppSettings { DefaultTop = value }.DefaultTop);

    [Fact]
    public void The_preview_of_a_step_keeps_the_top_of_the_query()
    {
        var q = new Query();
        var block = q.Parts[0];
        block.AddTable("Shop", "dbo", "Orders", new BuilderColumn[] { new() { Name = "Id", Type = "int" } }, 0, 0);
        block.UseTop = true;
        block.TopValue = "5";
        Assert.Contains("TOP (5)", SqlGenerator.PreviewUpTo(q, FlowStage.Columns, block));
        Assert.Equal("SELECT *\nFROM dbo.Orders AS o;", SqlGenerator.PreviewUpTo(q, FlowStage.Sources, block));
    }
}
