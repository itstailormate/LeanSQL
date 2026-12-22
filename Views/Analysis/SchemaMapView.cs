using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LeanSQL.Services;
using LeanSQL.Services.Analysis;

namespace LeanSQL.Views.Analysis;

/// <summary>
/// The Schema map tab (§9 of the design): read-only boxes and lines from real foreign keys, in Whole database or Around a table mode
/// (the steps count separately in each direction), with optional guessed links. One <see cref="MapRequest"/> tells what to draw.
/// <see cref="MapPlan"/> calculates it, not on the UI thread (the tab shows only the latest request). The side panel is
/// <see cref="MapSidePanel"/>.
/// </summary>
internal sealed class SchemaMapView : Grid, IAnalysisView
{
    private readonly AnalysisWindow _host;
    private readonly MapCanvas _canvas = new();
    private readonly MapSidePanel _side;
    private readonly ScaleTransform _zoom = new(1, 1);
    private readonly TextBlock _note = AnalysisUi.Text("", "Lean.WarningBrush", 12);
    private readonly TextBlock _empty = AnalysisUi.Text("", "Lean.MutedBrush", 13);
    private readonly TablePicker _centreBox = new() { Width = 300, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Button _zoomText;
    private readonly ScrollViewer _scroller;
    private readonly SegmentGroup _modeGroup, _stepsGroup;

    // The content of the map (mode, centre, steps, columns, and if the user selected Whole). The selection and the
    // filter change only its style.
    private MapRequest _request = new(MapMode.Whole, null, 1, MapColumns.Keys, ShowNoLinks: false, UserChoseWhole: false, FirstLook: false);
    private MapPlan? _plan; // the plan on the screen
    private DatabasePicture? _planFor; // the picture for this drawing: if the picture is different, the next drawing is a first look
    private int? _selected;
    private string _filter = "";
    private int _version;

    // The app calculates this one time for each picture and same-prefix setting, at the first use (they do not depend
    // on mode or centre). It is a Lazy.
    // Thus, a background thread can read it safely.
    private (DatabasePicture Picture, bool SamePrefix, Lazy<IReadOnlyList<GuessedLink>> Links)? _guessCache;

    public SchemaMapView(AnalysisWindow host)
    {
        _host = host;
        _side = new MapSidePanel(host);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });

        // Toolbar
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 7, 10, 7) };
        _modeGroup = new SegmentGroup(["Whole database", "Around a table"], 0, i =>
        {
            var mode = (MapMode)i;
            _note.Text = "";
            _request = mode == MapMode.Whole
                ? _request with { Mode = mode, UserChoseWhole = true }
                : _request with { Mode = mode, Centre = _request.Centre ?? _selected };
            ShowModeControls();
            _ = RecomputeAsync(scrollTo: mode == MapMode.Around ? _request.Centre : null);
        });
        bar.Children.Add(_modeGroup);
        _stepsGroup = new SegmentGroup(["1 step", "2 steps", "3 steps"], 0, i => Change(_request with { Steps = i + 1 }));
        bar.Children.Add(_stepsGroup);
        bar.Children.Add(_centreBox);
        var show = AnalysisUi.Text("Show", "Lean.SubtleTextBrush", 12);
        show.Margin = new Thickness(6, 0, 8, 0);
        bar.Children.Add(show);
        bar.Children.Add(new SegmentGroup(["Names", "Keys", "All columns"], (int)_request.Columns, i => Change(_request with { Columns = (MapColumns)i })));
        // Zoom: − / + change it by one step, the percentage sets it to 100%, Fit shows the full map (Ctrl+wheel also zooms).
        var zoomOut = AnalysisUi.SmallButton("−", () => SetZoom(_zoom.ScaleX / 1.25), "Zoom out (Ctrl+wheel)");
        _zoomText = AnalysisUi.SmallButton("100%", () => SetZoom(1), "Back to 100%");
        _zoomText.MinWidth = 52;
        _zoomText.Margin = new Thickness(2, 0, 0, 0);
        var zoomIn = AnalysisUi.SmallButton("+", () => SetZoom(_zoom.ScaleX * 1.25), "Zoom in (Ctrl+wheel)");
        zoomIn.Margin = new Thickness(2, 0, 0, 0);
        var fit = AnalysisUi.SmallButton("Fit", FitZoom, "Zoom so the whole map fits");
        bar.Children.Add(zoomOut);
        bar.Children.Add(_zoomText);
        bar.Children.Add(zoomIn);
        bar.Children.Add(fit);
        _note.Margin = new Thickness(12, 0, 0, 0);
        _note.TextWrapping = TextWrapping.Wrap;
        bar.Children.Add(_note);
        var barHost = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barHost.SetResourceReference(Border.BackgroundProperty, "Lean.PanelBg");
        barHost.SetResourceReference(Border.BorderBrushProperty, "Lean.LineBrush");
        SetColumnSpan(barHost, 2);
        Children.Add(barHost);

        _centreBox.ToolTip = "The table to centre the map on: type part of its name to search";
        _centreBox.Picked += (_, id) => { if (id != _request.Centre) Centre(id); };

        // Map
        _canvas.LayoutTransform = _zoom;
        _scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _canvas,
        };
        _scroller.SetResourceReference(Control.BackgroundProperty, "Lean.CanvasBrush");
        DragPan.SetEnabled(_scroller, true);
        _scroller.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            SetZoom(_zoom.ScaleX * (e.Delta > 0 ? 1.1 : 1 / 1.1));
            e.Handled = true;
        };
        var mapHost = new Grid();
        mapHost.Children.Add(_scroller);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.MaxWidth = 480;
        _empty.IsHitTestVisible = false;
        mapHost.Children.Add(_empty);
        SetRow(mapHost, 1);
        Children.Add(mapHost);

        _canvas.BoxClicked += (_, id) => Select(id);
        _canvas.BoxMenu = BoxMenu;
        _canvas.GuessMenu = GuessMenu;

        // Side panel
        _side.OptionsChanged += (_, _) => _ = RecomputeAsync();
        _side.SelectRequested += (_, id) => Select(id);
        _side.CentreRequested += (_, id) => Centre(id);
        SetRow(_side, 1);
        SetColumn(_side, 1);
        Children.Add(_side);

        host.Events.OnThemeChanged((_, _) => _canvas.ThemeChanged());
        ShowModeControls();
    }

    public IReadOnlyList<(string Label, Action Run)> ExportChoices =>
    [
        ("Picture (PNG)…", () => SavePicture(png: true)),
        ("Picture (SVG)…", () => SavePicture(png: false)),
        ("Relationships (CSV)…", () =>
        {
            if (_host.Picture is { } p)
                FileExport.SaveCsv(this, $"{FileExport.SafeName(_host.Database)} relationships.csv",
                    w => AnalysisExport.Relationships(w, p, _side.GuessLinks ? GuessesFor(p).Value : null));
        }),
    ];

    public void ShowPicture()
    {
        if (_host.Picture is not { } p) return;
        if (_selected is { } s && p.Table(s) == null) _selected = null;
        if (_request.Centre is { } c && p.Table(c) == null) _request = _request with { Centre = null };
        _side.NewPicture();
        FillCentreBox(p);
        _ = RecomputeAsync();
    }

    public void ApplyFilter(string text)
    {
        _filter = text;
        _canvas.Restyle(_selected, _filter);
    }

    /// <summary>
    /// Around a table, with <paramref name="id"/> in the centre (from the Overview, the side panel, a box or the centre
    /// box).
    /// </summary>
    public void Centre(int id)
    {
        _selected = id;
        _note.Text = "";
        _request = _request with { Mode = MapMode.Around, Centre = id };
        ShowModeControls();
        _ = RecomputeAsync(scrollTo: id);
    }

    private const double MinZoom = 0.1, MaxZoom = 2.0;

    private void SetZoom(double scale)
    {
        scale = Math.Clamp(scale, MinZoom, MaxZoom);
        _zoom.ScaleX = _zoom.ScaleY = scale;
        _zoomText.Content = $"{scale * 100:0}%";
    }

    /// <summary>Shows the full map (never more than 100%).</summary>
    private void FitZoom()
    {
        if (_plan?.Scene is not { Boxes.Count: > 0 } scene || _scroller.ViewportWidth <= 0) return;
        SetZoom(Math.Min(1, Math.Min(_scroller.ViewportWidth / scene.Size.Width, _scroller.ViewportHeight / scene.Size.Height)));
    }

    private void Change(MapRequest request)
    {
        _request = request;
        _ = RecomputeAsync();
    }

    private void Select(int id)
    {
        _selected = id;
        _canvas.Restyle(_selected, _filter);
        RenderSide();
    }

    // ───────────────────────────── modes ─────────────────────────────

    /// <summary>Sets the mode buttons, steps and centre box as the request tells (without click events).</summary>
    private void ShowModeControls()
    {
        _modeGroup.Select((int)_request.Mode);
        var around = _request.Mode == MapMode.Around ? Visibility.Visible : Visibility.Collapsed;
        _stepsGroup.Visibility = around;
        _centreBox.Visibility = around;
        SetCentreBox();
    }

    private void FillCentreBox(DatabasePicture p)
    {
        _centreBox.SetTables(p.Tables.OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(t => new TablePicker.Choice(t.ObjectId, t.FullName)));
        SetCentreBox();
    }

    private void SetCentreBox() => _centreBox.Show(_request.Centre);

    // ───────────────────────────── drawing ─────────────────────────────

    private async Task RecomputeAsync(int? scrollTo = null)
    {
        if (_host.Picture is not { } p) return;
        var version = ++_version;
        // Until a drawing of this picture is on the screen, each request is its first look. Thus, a setting change while the app
        // still calculates the first drawing cannot skip the large-database rule.
        var firstLook = !ReferenceEquals(_planFor, p);
        var request = _request with { ShowNoLinks = _side.ShowNoLinks, FirstLook = firstLook, GuessIn = App.Settings.AnalysisGuessLinksIn };
        var guesses = _side.GuessLinks ? GuessesFor(p) : null;

        try
        {
            var plan = await Task.Run(() => MapPlan.Compute(p, request, guesses?.Value ?? Array.Empty<GuessedLink>()));
            if (version != _version || !ReferenceEquals(p, _host.Picture)) return;
            Draw(p, plan, firstLook, scrollTo);
        }
        catch (Exception ex)
        {
            // No caller waits for this method. Thus, the method shows a failure (in the calculation or the drawing). It does not lose it.
            // But it shows nothing if a newer request replaced it.
            if (version != _version) return;
            _empty.Text = "Couldn't draw the map: " + ex.Message;
            _empty.Visibility = Visibility.Visible;
        }
    }

    private void Draw(DatabasePicture p, MapPlan plan, bool firstLook, int? scrollTo)
    {
        // A new picture sets the note again (the large-database note, or no note). Later drawings keep the note until the mode changes.
        if (firstLook) _note.Text = plan.Note ?? "";
        _request = _request with { Mode = plan.Mode, Centre = plan.Centre };
        if (plan.Note != null) _selected ??= plan.Centre;
        ShowModeControls();

        _empty.Text = p.Tables.Count == 0 ? "No tables here. Every table may be in a schema that is left out."
            : plan.Scene.Boxes.Count == 0 ? "No foreign keys between these tables. Switch on “Show tables with no links”, or “Guess links from names”."
            : "";
        _empty.Visibility = _empty.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        _plan = plan;
        _planFor = p;
        _canvas.Show(p, plan.Scene, _selected, _filter);
        RenderSide();
        var target = scrollTo ?? (plan.Note != null ? plan.Centre : null);
        if (target is { } t)
            _ = Dispatcher.BeginInvoke(() => _canvas.BoxElement(t)?.BringIntoView(new Rect(-120, -80, MapScene.BoxWidth + 240, 260)),
                System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The guessed links of <paramref name="p"/> for the current same-prefix setting (made again when one of the two
    /// changes).
    /// </summary>
    private Lazy<IReadOnlyList<GuessedLink>> GuessesFor(DatabasePicture p)
    {
        var samePrefix = App.Settings.AnalysisGuessSamePrefix;
        if (_guessCache is not { } cache || !ReferenceEquals(cache.Picture, p) || cache.SamePrefix != samePrefix)
            _guessCache = cache = (p, samePrefix, new Lazy<IReadOnlyList<GuessedLink>>(() => LinkGuesser.Guess(p, samePrefix)));
        return cache.Links;
    }

    private void RenderSide()
    {
        if (_host.Picture is not { } p) return;
        _side.Show(p, _selected, _side.GuessLinks ? GuessesFor(p).Value : Array.Empty<GuessedLink>(), _plan?.Layout.NoLinks.Count ?? 0);
    }

    // ───────────────────────────── menus ─────────────────────────────

    private ContextMenu BoxMenu(int id)
    {
        var menu = new ContextMenu();
        Item(menu, "Centre the map here", () => Centre(id));
        if (_host.Picture?.Table(id) is { } t)
            Item(menu, "Select top 1000 rows", () => _host.RequestQuery(new AnalysisQuery(Metadata.SelectTop(t.Schema, t.Name), true)));
        Select(id);
        return menu;
    }

    private ContextMenu GuessMenu(GuessedLink link)
    {
        var menu = new ContextMenu();
        Item(menu, "Check this link", () => { Select(link.ChildId); _ = _side.CheckAsync(link); }, _side.CanCheck);
        Item(menu, "Select the table", () => Select(link.ChildId));
        return menu;
    }

    private static void Item(ContextMenu menu, string header, Action click, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
    }

    // ───────────────────────────── export ─────────────────────────────

    private void SavePicture(bool png)
    {
        if (_plan?.Scene is not { Boxes.Count: > 0 } scene)
        {
            ThemedDialog.Notify(Window.GetWindow(this), DialogKind.Info, "Nothing to save", "The map has no tables to draw.");
            return;
        }
        FileExport.Save(this, png ? "PNG picture (*.png)|*.png" : "SVG picture (*.svg)|*.svg",
            $"{FileExport.SafeName(_host.Database)} schema map.{(png ? "png" : "svg")}", "Couldn't save the picture", path =>
            {
                if (png) WritePng(scene, path);
                else File.WriteAllText(path, scene.ToSvg(), new UTF8Encoding(false));
            });
    }

    /// <summary>
    /// The map on the canvas colour of the theme, at zoom 1, made smaller by <see cref="MapScene.PngScale"/>. Thus, a very large map cannot
    /// use all the memory.
    /// </summary>
    private void WritePng(MapScene scene, string path)
    {
        var scale = MapScene.PngScale(scene.Size);
        var w = Math.Max(1, (int)Math.Ceiling(scene.Size.Width * scale));
        var h = Math.Max(1, (int)Math.Ceiling(scene.Size.Height * scale));
        var area = new Rect(0, 0, scene.Size.Width, scene.Size.Height);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawRectangle(Theme.Brush("Lean.CanvasBrush"), null, area);
            dc.DrawRectangle(new VisualBrush(_canvas) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area },
                null, area);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
