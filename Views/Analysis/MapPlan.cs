using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

public enum MapMode { Whole, Around }

/// <summary>
/// The request to the map. <see cref="FirstLook"/>: the first drawing of a picture (after a read or a Leave out change).
/// <see cref="GuessIn"/>: the modes that show guessed links (a Database Analyzer setting). The caller gives them only if the setting is on.
/// </summary>
public sealed record MapRequest(MapMode Mode, int? Centre, int Steps, MapColumns Columns, bool ShowNoLinks, bool UserChoseWhole, bool FirstLook,
    GuessLinksIn GuessIn = GuessLinksIn.Both);

/// <summary>
/// The content of the map, calculated in one step without side effects (not on the UI thread): the mode and centre that
/// the map uses, the layout, the
/// scene to draw, and a note if a large database opened in Around a table in place of Whole (§10 of the design). If guessed
/// links show, they count as links: they bring tables in (Around a table), and they group and place tables (the two modes).
/// </summary>
public sealed record MapPlan(MapMode Mode, int? Centre, SchemaLayout Layout, MapScene Scene, string? Note)
{
    public static MapPlan Compute(DatabasePicture p, MapRequest r, IReadOnlyList<GuessedLink> guesses)
    {
        var guessEdges = guesses.Select(g => (g.ChildId, g.ParentId)).ToList();
        IReadOnlyList<(int, int)>? EdgesIn(MapMode m) => ShowsIn(r.GuessIn, m) ? guessEdges : null;

        // Calculate the layout of the full map only if it is necessary (Whole mode, or a first look that decides if the map is too large).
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
        // A centre without links still shows itself (it is in No links).
        var showNoLinks = r.ShowNoLinks || (mode == MapMode.Around && layout.Groups.Count == 0);
        var drawn = ShowsIn(r.GuessIn, mode) ? guesses : Array.Empty<GuessedLink>();
        return new MapPlan(mode, centre, layout, MapScene.Build(p, layout, r.Columns, drawn, showNoLinks), note);
    }

    /// <summary>True if guessed links show (and count) in <paramref name="mode"/>.</summary>
    public static bool ShowsIn(GuessLinksIn setting, MapMode mode) =>
        setting == GuessLinksIn.Both || (setting == GuessLinksIn.AroundATable) == (mode == MapMode.Around);

    private static int? MostReferenced(DatabasePicture p) => SchemaGraph.MostReferenced(p, 1).Select(x => (int?)x.ObjectId).FirstOrDefault();
}
