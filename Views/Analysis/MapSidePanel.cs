using System.Windows;
using System.Windows.Controls;
using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

/// <summary>
/// The side panel of the schema map. It contains the map switches (guess links, show tables without links), the selected table with its
/// references (indexed / cascade / self / not trusted), its guessed links with Check this link, and the most referenced
/// tables. It owns the checks (one at a time, can be cancelled). The map tells it what to show and gets the selected item.
/// </summary>
internal sealed class MapSidePanel : Border
{
    private readonly AnalysisWindow _host;
    private readonly StackPanel _panel = new() { Margin = new Thickness(14, 12, 14, 12) };
    private readonly CheckBox _guessSwitch = new() { Content = "Guess links from names", Margin = new Thickness(0, 0, 0, 6) };
    private readonly CheckBox _noLinksSwitch = new() { Content = "Show tables with no links", Margin = new Thickness(0, 0, 0, 12) };
    private readonly RunLifetime _check = new();
    private readonly Dictionary<GuessedLink, string> _checkResults = new();
    private GuessedLink? _checking;
    private (bool On, GuessLinksIn In, bool SamePrefix) _seen;

    private static (bool On, GuessLinksIn In, bool SamePrefix) Current() =>
        (App.Settings.AnalysisGuessLinks, App.Settings.AnalysisGuessLinksIn, App.Settings.AnalysisGuessSamePrefix);

    private DatabasePicture? _picture;
    private int? _selected;
    private IReadOnlyList<GuessedLink> _guesses = [];

    public MapSidePanel(AnalysisWindow host)
    {
        _host = host;
        Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _panel };
        BorderThickness = new Thickness(1, 0, 0, 0);
        SetResourceReference(BackgroundProperty, "Lean.PanelBg");
        SetResourceReference(BorderBrushProperty, "Lean.LineBrush");

        _guessSwitch.SetResourceReference(Control.ForegroundProperty, "Lean.TextBrush");
        _noLinksSwitch.SetResourceReference(Control.ForegroundProperty, "Lean.TextBrush");
        _guessSwitch.ToolTip = $"Grey dashed lines where column names suggest a link with no foreign key ({LinkGuesser.DrawFrom}% or more). " +
                               "They count as links: they bring tables in around a table and group the map. Settings › Database Analyzer sets which modes show them.";
        // The switch is the Database Analyzer setting "Show guessed links in Schema map". It is one value. It is saved, and all
        // open analyzer windows and the Settings window share it.
        _guessSwitch.IsChecked = App.Settings.AnalysisGuessLinks;
        _guessSwitch.Click += (_, _) =>
        {
            App.Settings.AnalysisGuessLinks = GuessLinks;
            App.Settings.Save(); // the Saved event below draws this window and the other windows again
        };
        _seen = Current();
        host.Events.OnSettingsSaved((_, _) =>
        {
            // Draw again when a guessed-links setting changed (from this switch, from a switch in a different window, or from Settings).
            if (Current() == _seen) return;
            _seen = Current();
            _guessSwitch.IsChecked = App.Settings.AnalysisGuessLinks;
            OptionsChanged?.Invoke(this, EventArgs.Empty);
        });
        _noLinksSwitch.Click += (_, _) => OptionsChanged?.Invoke(this, EventArgs.Empty);
        host.Closed += (_, _) => _check.Cancel();
    }

    public bool GuessLinks => _guessSwitch.IsChecked == true;
    public bool ShowNoLinks => _noLinksSwitch.IsChecked == true;

    /// <summary>One of the switches changed. The map draws again.</summary>
    public event EventHandler? OptionsChanged;
    public event EventHandler<int>? SelectRequested;
    public event EventHandler<int>? CentreRequested;

    /// <summary>A new picture (after a read or Leave out). The results of earlier checks are no longer valid.</summary>
    public void NewPicture() => _checkResults.Clear();

    /// <summary>
    /// Shows <paramref name="selected"/> of <paramref name="picture"/>, and <paramref name="guesses"/> if guessing is
    /// on.
    /// </summary>
    public void Show(DatabasePicture picture, int? selected, IReadOnlyList<GuessedLink> guesses, int noLinks)
    {
        _picture = picture;
        _selected = selected;
        _guesses = guesses;
        _noLinksSwitch.Content = $"Show tables with no links ({noLinks:N0})";
        Render();
    }

    public bool CanCheck => _checking == null;

    public async Task CheckAsync(GuessedLink link)
    {
        if (_picture is not { } p || _checking != null) return;
        _checking = link;
        var token = _check.Begin();
        Render();
        try
        {
            var result = await CheckLink.RunAsync(_host.Session, _host.Database, p, link, token);
            _checkResults[link] = CheckLink.Describe(p, link, result);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            _checkResults[link] = "Check cancelled.";
        }
        catch (Exception ex)
        {
            _checkResults[link] = "Couldn't check: " + ex.Message;
        }
        finally
        {
            _check.End();
            _checking = null;
        }
        Render();
    }

    // ───────────────────────────── rendering ─────────────────────────────

    private void Render()
    {
        _panel.Children.Clear();
        _panel.Children.Add(_guessSwitch);
        _panel.Children.Add(_noLinksSwitch);
        if (_picture is not { } p) return;

        if (_selected is { } id && p.Table(id) is { } table) RenderSelected(p, table);

        Heading($"Most referenced (top {SchemaGraph.MostReferencedCount})");
        var top = SchemaGraph.MostReferenced(p);
        if (top.Count == 0) Note("No foreign keys in this database (after Leave out).");
        foreach (var (objectId, incoming) in top)
            _panel.Children.Add(AnalysisUi.ClickRow(AnalysisUi.Pair(p.Table(objectId)!.FullName, $"{incoming} referencing"),
                () => CentreRequested?.Invoke(this, objectId), "Centre the map on this table"));
    }

    private void RenderSelected(DatabasePicture p, AnalysedTable table)
    {
        var title = AnalysisUi.Text(table.FullName, size: 15, weight: FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        _panel.Children.Add(title);
        Note($"{AnalysisUi.Count(table.Rows)} rows · {table.Columns.Count} columns · {AnalysisUi.Size(table.UsedKb)}");
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        var centre = AnalysisUi.SmallButton("Centre here", () => CentreRequested?.Invoke(this, table.ObjectId));
        centre.Margin = new Thickness(0, 0, 6, 0);
        actions.Children.Add(centre);
        actions.Children.Add(AnalysisUi.SmallButton("Select top 1000", () =>
            _host.RequestQuery(new AnalysisQuery(Metadata.SelectTop(table.Schema, table.Name), true))));
        _panel.Children.Add(actions);

        var outgoing = p.ForeignKeys.Where(f => f.ChildId == table.ObjectId).ToList();
        var incoming = p.ForeignKeys.Where(f => f.ParentId == table.ObjectId && !f.IsSelf).ToList();

        Heading($"References ({outgoing.Count})");
        if (outgoing.Count == 0) Note("None.");
        foreach (var fk in outgoing) FkRow(p, fk, fk.ParentId);

        Heading($"Referenced by ({incoming.Count})");
        if (incoming.Count == 0) Note("None.");
        foreach (var fk in incoming) FkRow(p, fk, fk.ChildId);

        if (GuessLinks)
        {
            var guesses = _guesses.Where(g => g.ChildId == table.ObjectId || g.ParentId == table.ObjectId).OrderByDescending(g => g.Score).ToList();
            Heading($"Guessed links ({guesses.Count})");
            if (guesses.Count == 0) Note("None.");
            foreach (var g in guesses) GuessRow(p, g);
        }
        _panel.Children.Add(new Border { Height = 10 });
    }

    /// <summary>The other table of a foreign key, the columns of the child, and its flags (no index shows as a warning).</summary>
    private void FkRow(DatabasePicture p, AnalysedForeignKey fk, int otherId)
    {
        var other = p.Table(otherId)?.FullName ?? "?";
        var columns = RelationshipFlags.ColumnNames(p, fk.ChildId, fk.Columns.Select(c => c.Child));
        var stack = new StackPanel();
        stack.Children.Add(AnalysisUi.Text($"{other} ({columns})", size: 12));
        stack.Children.Add(AnalysisUi.Text(RelationshipFlags.Describe(p, fk), RelationshipFlags.Indexed(p, fk) ? "Lean.SubtleTextBrush" : "Lean.WarningBrush", 11));
        _panel.Children.Add(AnalysisUi.ClickRow(stack, () => SelectRequested?.Invoke(this, otherId), $"{fk.Name} — click to select {other}"));
    }

    private void GuessRow(DatabasePicture p, GuessedLink g)
    {
        var child = p.Table(g.ChildId)!;
        var parent = p.Table(g.ParentId)!;
        var stack = new StackPanel { Margin = new Thickness(6, 3, 6, 6) };
        var text = AnalysisUi.Text($"{child.Name}.{child.Column(g.ChildColumn)!.Name} → {parent.Name}.{parent.Column(g.ParentColumn)!.Name} · {g.Score}%", size: 12);
        text.TextWrapping = TextWrapping.Wrap;
        text.ToolTip = g.Reason;
        stack.Children.Add(text);
        if (_checkResults.TryGetValue(g, out var result))
        {
            var r = AnalysisUi.Note(result);
            r.FontSize = 11;
            stack.Children.Add(r);
        }
        var button = ReferenceEquals(_checking, g)
            ? AnalysisUi.SmallButton("Checking… Cancel", () => _check.Cancel())
            : AnalysisUi.SmallButton("Check this link", () => _ = CheckAsync(g),
                $"Looks up the first {CheckLink.SampleSize:N0} non-NULL values of the column in the other table (reads table data)");
        button.Margin = new Thickness(0, 4, 0, 0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.IsEnabled = _checking == null || ReferenceEquals(_checking, g);
        stack.Children.Add(button);
        _panel.Children.Add(stack);
    }

    private void Heading(string text)
    {
        var h = AnalysisUi.Heading(text);
        h.Margin = new Thickness(0, 12, 0, 4);
        _panel.Children.Add(h);
    }

    private void Note(string text)
    {
        var n = AnalysisUi.Note(text);
        n.Margin = new Thickness(6, 0, 0, 2);
        _panel.Children.Add(n);
    }
}
