using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using LeanSQL.Services;

namespace LeanSQL.Views.Editing;

/// <summary>
/// SmartAssist in a query editor. Half a second after the typing stops, the app checks the script
/// (<see cref="SmartAssistCheck"/>), and mistakes get a wavy underline: red for a table or column that
/// does not exist, yellow for a syntax error. If the mouse is on a mistake, a popup explains it and gives the probable fix
/// ("Use dbo.Parcels") or Ignore (for that name, in this editor). Settings switches it on and off.
/// </summary>
public sealed class SmartAssist
{
    private readonly TextEditor _editor;
    private readonly ServerSession _session;
    private readonly Func<string> _database;
    private readonly Underlines _underlines = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly HoverPopup _popup;
    private Issue? _explained; // the mistake in the popup
    private readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);
    private readonly OneAtATime _check; // a check of a long script takes seconds

    public SmartAssist(TextEditor editor, ServerSession session, Func<string> database)
    {
        _editor = editor;
        _session = session;
        _database = database;
        _check = new OneAtATime(CheckAsync);
        editor.TextArea.TextView.BackgroundRenderers.Add(_underlines);
        _popup = new HoverPopup(editor.TextArea.TextView);

        _timer.Tick += async (_, _) =>
        {
            _timer.Stop();
            await _check.RunAsync();
        };
        editor.Document.TextChanged += (_, _) =>
        {
            _popup.Close();
            _timer.Stop();
            _timer.Start();
        };
        editor.TextArea.TextView.MouseHover += OnMouseHover;
        editor.TextArea.LostKeyboardFocus += (_, _) =>
        {
            if (!_popup.IsMouseOver) _popup.Close();
        };
        Subscribe();
        editor.Unloaded += (_, _) => Unsubscribe();
        editor.Loaded += (_, _) =>
        {
            Subscribe();
            _timer.Start();
        };
    }

    /// <summary>Does the check again now (for example, after a database change).</summary>
    public void Recheck()
    {
        _timer.Stop();
        _timer.Start();
    }

    private void OnSettingsSaved(object? sender, EventArgs e) => Recheck();

    // The catalog event comes from the thread that completed a run or a refresh.
    private void OnCatalogChanged(object? sender, EventArgs e) => _editor.Dispatcher.InvokeAsync(Recheck);

    private Subscriptions? _events;

    /// <summary>Static events keep a closed tab in memory. Thus, listen only while the editor is on the screen.</summary>
    private void Subscribe()
    {
        Unsubscribe();
        _events = new Subscriptions().OnSettingsSaved(OnSettingsSaved).OnCatalogChanged(OnCatalogChanged);
    }

    private void Unsubscribe() => _events?.Dispose();

    private async Task CheckAsync()
    {
        var settings = App.Settings;
        if (!settings.SmartAssist || (!settings.SmartAssistNames && !settings.SmartAssistSyntax) ||
            _editor.Document.TextLength > SmartAssistCheck.MaxLength) // before the text is read: that makes a copy of it
        {
            Show(Array.Empty<Issue>());
            return;
        }

        var text = _editor.Text;
        var version = _editor.Document.Version;
        var database = _database();
        var options = new CheckOptions(settings.SmartAssistSyntax, settings.SmartAssistNames, _ignored.ToHashSet(StringComparer.OrdinalIgnoreCase));
        List<Issue> issues;
        try
        {
            issues = await Task.Run(() => SmartAssistCheck.CheckAsync(text, database,
                db => SqlCatalog.KnownObjectsAsync(_session, db),
                (db, schema, table) => SqlCatalog.ColumnsAsync(_session, db, schema, table),
                options));
        }
        catch (Exception)
        {
            return; // a check that fails tells nothing. The next edit tries again.
        }
        if (_check.IsOutdated || version != _editor.Document.Version) return; // the user typed during the check: a newer check follows
        Show(issues);
    }

    private void Show(IReadOnlyList<Issue> issues)
    {
        _underlines.Issues = issues;
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // ───────────────────────────── hover ─────────────────────────────

    private void OnMouseHover(object sender, MouseEventArgs e)
    {
        var view = _editor.TextArea.TextView;
        var position = view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset);
        if (position == null) return;
        var offset = _editor.Document.GetOffset(position.Value.Location);
        if (_underlines.Issues.FirstOrDefault(i => offset >= i.Offset && offset <= i.Offset + i.Length) is not { } issue) return;

        e.Handled = true;
        if (_popup.IsOpen && issue == _explained) return; // the popup must not follow a mouse that moves on the same text
        _explained = issue;
        _popup.Show(Explain(issue), Underlines.TextOf(issue, _editor.Document.TextLength), e.GetPosition(view));
    }

    /// <summary>The message, the probable fix and the buttons.</summary>
    private FrameworkElement Explain(Issue issue)
    {
        var panel = new StackPanel { MaxWidth = 380 };
        var title = new TextBlock { Text = issue.Message, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(TextBlock.ForegroundProperty, issue.Kind == IssueKind.Syntax ? "Lean.BusyBrush" : "Lean.ErrorBrush");
        panel.Children.Add(title);

        if (issue.Suggestion is { } fix)
        {
            var hint = new TextBlock { Margin = new Thickness(0, 5, 0, 0), FontSize = 12, TextWrapping = TextWrapping.Wrap };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Lean.SubtleTextBrush");
            hint.Inlines.Add("Did you mean ");
            hint.Inlines.Add(new System.Windows.Documents.Run(fix) { FontWeight = FontWeights.SemiBold });
            hint.Inlines.Add("?");
            panel.Children.Add(hint);
        }
        else if (issue.Kind != IssueKind.Syntax)
        {
            var hint = new TextBlock { Margin = new Thickness(0, 5, 0, 0), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Text = $"Not found in {_database()}." };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Lean.SubtleTextBrush");
            panel.Children.Add(hint);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        if (issue.Suggestion is { } replacement)
            buttons.Children.Add(MakeButton($"Use {replacement}", () =>
            {
                _editor.Document.Replace(issue.Offset, issue.Length, replacement);
                _popup.Close();
            }));
        if (issue.Kind != IssueKind.Syntax)
            buttons.Children.Add(MakeButton("Ignore", () =>
            {
                _ignored.Add(issue.Name);
                _popup.Close();
                Show(_underlines.Issues.Where(i => !string.Equals(i.Name, issue.Name, StringComparison.OrdinalIgnoreCase)).ToList());
            }, "Don't underline this name again in this tab"));
        if (buttons.Children.Count > 0) panel.Children.Add(buttons);
        return panel;
    }

    private static Button MakeButton(string text, Action click, string? tip = null)
    {
        var button = new Button { Content = AccessKeys.Literal(text), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip, Focusable = false };
        button.SetResourceReference(FrameworkElement.StyleProperty, "SmallButton");
        button.Click += (_, _) => click();
        return button;
    }

    // ───────────────────────────── drawing ─────────────────────────────

    /// <summary>Wavy lines below the text of each issue.</summary>
    private sealed class Underlines : IBackgroundRenderer
    {
        public IReadOnlyList<Issue> Issues { get; set; } = Array.Empty<Issue>();

        public KnownLayer Layer => KnownLayer.Selection;

        /// <summary>The text with the line below it. It has one character or more, so that there is something to see.</summary>
        public static TextSegment TextOf(Issue issue, int textLength) =>
            new() { StartOffset = issue.Offset, Length = Math.Max(1, Math.Min(issue.Length, textLength - issue.Offset)) };

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (Issues.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0) return;
            var length = textView.Document.TextLength;
            foreach (var issue in Issues)
            {
                if (issue.Offset > length) continue;
                var pen = new Pen(Theme.Brush(issue.Kind == IssueKind.Syntax ? "Lean.BusyBrush" : "Lean.ErrorBrush"), 1.2);
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, TextOf(issue, length)))
                    drawingContext.DrawGeometry(null, pen, Wave(rect));
            }
        }

        private static Geometry Wave(Rect rect)
        {
            const double step = 2.5;
            var y = rect.Bottom - 1.5;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(rect.Left, y), false, false);
                var up = true;
                for (var x = rect.Left + step; x <= rect.Right + step; x += step, up = !up)
                    g.LineTo(new Point(Math.Min(x, rect.Right), up ? y - step : y), true, true);
            }
            geometry.Freeze();
            return geometry;
        }
    }
}
