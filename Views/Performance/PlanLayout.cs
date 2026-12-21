using System.Windows;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views.Performance;

/// <summary>
/// Where each operator's box goes, SSMS style: the root (the statement) at the left, each operator's inputs
/// in the next column to its right, stacked top to bottom; a parent sits level with its first input.
/// Pure (sizes in, positions out), so the drawing code only draws.
/// </summary>
public static class PlanLayout
{
    public static Dictionary<PlanOperator, Point> Arrange(PlanOperator root, Func<PlanOperator, double> heightOf,
        double boxWidth, double columnGap, double rowGap, double margin)
    {
        var places = new Dictionary<PlanOperator, Point>();
        var nextTop = margin; // the first free y below everything placed so far

        void Place(PlanOperator op, int depth)
        {
            var top = nextTop;
            foreach (var child in op.Children) Place(child, depth + 1);
            if (op.Children.Count > 0) top = places[op.Children[0]].Y;
            nextTop = Math.Max(nextTop, top + heightOf(op) + rowGap);
            places[op] = new Point(margin + depth * (boxWidth + columnGap), top);
        }

        Place(root, 0);
        return places;
    }
}
