using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

public enum MapMode { Whole, Around }

/// <summary>
/// What the map is asked to show. <see cref="FirstLook"/>: the first drawing of a picture (read or Leave out change).
/// <see cref="GuessIn"/>: the modes guessed links show in (Database Analyzer setting); they're passed in only when on.
/// </summary>
public sealed record MapRequest(MapMode Mode, int? Centre, int Steps, MapColumns Columns, bool ShowNoLinks, bool UserChoseWhole, bool FirstLook,
    GuessLinksIn GuessIn = GuessLinksIn.Both);

/// <summary>
/// What the map shows, worked out in one pure step (off the UI thread): the mode and centre actually used, the layout, the
/// scene to draw, and a note when a big database opened Around a table instead of Whole (§10 of the design). Where guessed
/// links show, they count as links: they bring tables in (Around a table) and group and place them (both modes).
/// </summary>
public sealed record MapPlan(MapMode Mode, int? Centre, SchemaLayout Layout, MapScene Scene, string? Note)
{
    public static MapPlan Compute(DatabasePicture p, MapRequest r, IReadOnlyList<GuessedLink> guesses)
    {
        var guessEdges = guesses.Select(g => (g.ChildId, g.ParentId)).ToList();
        IReadOnlyList<(int, int)>? EdgesIn(MapMode m) => ShowsIn(r.GuessIn, m) ? guessEdges : null;

        // The whole map's layout only when it's needed (Whole mode, or a first look deciding whether it's too big).
        SchemaLayout? whole = null;
        SchemaLayout Whole() => whole ??= SchemaGraph.Whole(p, EdgesIn(MapMode.Whole));
        var mode = r.Mode;
        var centre = r.Centre;
        string? note = null;

        if (r.FirstLook && mode == MapMode.Whole && !r.UserChoseWhole && Whole().TooBig)
        {
            mode = MapMode.Around;
            centre = MostReferenced(p);
            note = $"This database has {Whole().LinkedTables:N0} linked tables, so the map opened around its most referenced table. " +
                   "Whole database is still there.";
        }
        if (mode == MapMode.Around) centre ??= MostReferenced(p) ?? p.Tables.FirstOrDefault()?.ObjectId;

        var around = EdgesIn(MapMode.Around);
        var layout = mode == MapMode.Around && centre is { } id ? SchemaGraph.Layout(p, SchemaGraph.Around(p, id, r.Steps, around), around) : Whole();
        // A centre with no links still shows itself (it's in No links).
        var showNoLinks = r.ShowNoLinks || (mode == MapMode.Around && layout.Groups.Count == 0);
        var drawn = ShowsIn(r.GuessIn, mode) ? guesses : Array.Empty<GuessedLink>();
        return new MapPlan(mode, centre, layout, MapScene.Build(p, layout, r.Columns, drawn, showNoLinks), note);
    }

    /// <summary>Whether guessed links show (and count) in <paramref name="mode"/>.</summary>
    public static bool ShowsIn(GuessLinksIn setting, MapMode mode) =>
        setting == GuessLinksIn.Both || (setting == GuessLinksIn.AroundATable) == (mode == MapMode.Around);

    private static int? MostReferenced(DatabasePicture p) => SchemaGraph.MostReferenced(p, 1).Select(x => (int?)x.ObjectId).FirstOrDefault();
}
