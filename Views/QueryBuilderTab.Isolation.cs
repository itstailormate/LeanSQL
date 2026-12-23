using System.Windows;
using LeanSQL.Builder;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views;

/// <summary>One block of the query alone: runs the open block (Shift+F5), or runs or opens a chip or box (right-click).</summary>
public partial class QueryBuilderTab
{
    /// <summary>Runs the open block. Execute itself always runs the full query.</summary>
    public void ExecuteBlock() => RunBlock(_block, preview: false);

    private void RunBlock(QueryBlock block, bool preview)
    {
        if (Results.IsRunning) return;
        if (Isolation.WhyNot(_query, block) is { } reason)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Nothing to run alone", reason);
            return;
        }
        var kind = block.Role switch
        {
            BlockRole.Cte => "CTE",
            BlockRole.Subquery => "SUB",
            _ => ""
        };
        _ = RunHereAsync(Isolation.Sql(_query, block), preview ? RunMode.Preview : RunMode.Normal, new RunAlone(kind, _query.Label(block)));
    }

    /// <summary>
    /// Opens a copy of the block in a new tab. This query does not change. The menu is off if the block cannot be alone.
    /// </summary>
    private void OpenAsOwn(QueryBlock block) => VisualQueryRequested?.Invoke(this, QueryCopy.OfBlock(_query, block));

    /// <summary>"Preview up to this step" is off for a subselect that uses the query around it.</summary>
    private void UpdatePreviewStep()
    {
        var reason = IsFlow && _flow.Selected.Block is { Role: BlockRole.Subquery } sub ? Isolation.WhyNot(_query, sub) : null;
        PreviewStepButton.IsEnabled = !Results.IsRunning && reason == null;
        PreviewStepButton.ToolTip = reason ??
            "Run the query only up to the selected step and show the first 100 rows below: where do rows disappear?";
    }
}
