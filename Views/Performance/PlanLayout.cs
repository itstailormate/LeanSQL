using System.Windows;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views.Performance;

/// <summary>
/// The position of the box of each operator, in SSMS style. The root (the statement) is on the left. The inputs of each operator
/// are in the next column to its right, from top to bottom. A parent is at the same level as its first input.
/// This has no side effects (sizes in, positions out). Thus, the drawing code only draws.
/// </summary>
public static class PlanLayout
{
    public static Dictionary<PlanOperator, Point> Arrange(PlanOperator root, Func<PlanOperator, double> heightOf,
        double boxWidth, double columnGap, double rowGap, double margin)
    {
        var places = new Dictionary<PlanOperator, Point>();
        var nextTop = margin; // the first free y position below all items placed until now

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
