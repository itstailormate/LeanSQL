using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using LeanSQL.Builder.Import;
using LeanSQL.Services;
using LeanSQL.Services.History;
using LeanSQL.Services.Plans;
using LeanSQL.Views.Editing;

namespace LeanSQL.Views;

/// <summary>
/// One query window: the editor at the top, the results below. The results panel owns the connection.
/// The connection stays open, the same as in SSMS. Thus, temp tables and SET options stay between runs.
/// </summary>
public partial class QueryTab : UserControl, IRunnableTab, ISavableTab
{
    private static readonly TabNumbers Numbers = new();

    private readonly TabName _name;
    private readonly int _number;

    private readonly Subscriptions _events = new();

    public ServerSession Session { get; }
    public string Database => Results.Database;
    private SavedFile? _file;
    public string? FilePath => _file?.Path;
    public bool IsDirty { get; private set; }
    public ResultsPanel Results => ResultsArea.Results;

    public string Title => _name.Text;
    public string Header => Title + (IsDirty ? " •" : "");
    public string HeaderToolTip => $"{Session.Server} · {Database}" + (FilePath != null ? $"\n{FilePath}" : "");
    public int CaretLine => Editor.TextArea.Caret.Line;
    public int CaretColumn => Editor.TextArea.Caret.Column;

    /// <summary>The title, the dirty flag, the run state, the database or the status changed.</summary>
    public event EventHandler? StateChanged;
    public event EventHandler? CaretMoved;

    /// <param name="text">The initial text of the editor. It does not mark the tab as changed.</param>
    /// <param name="number">For a tab that comes back after a crash: the number of its automatic name.</param>
    public QueryTab(ServerSession session, string? database, string? text = null, SavedFile? file = null, int? number = null)
    {
        InitializeComponent();
        _number = Numbers.Take(number);
        _name = new TabName(() => FilePath != null ? Path.GetFileName(FilePath) : $"Query {_number}");
        Session = session;
        Results.Attach(session, string.IsNullOrWhiteSpace(database) ? session.DefaultDatabase : database);
        Results.StateChanged += (_, _) => Raise();
        ResultsArea.Attach(ResultsRow, EditorRow, 300);
        Results.ErrorLineActivated += (_, line) => GoToLine(line);
        _file = file;

        SqlEditor.Configure(Editor);
        EditorDrop.Attach(Editor); // tables and columns dragged from the explorer insert their names
        _ = new SqlCompletion(Editor, session, () => Database); // has the same lifetime as the editor (event handlers)
        _smartAssist = new SmartAssist(Editor, session, () => Database);
        _events.OnThemeChanged((_, _) => SqlEditor.ApplyTheme(Editor));

        if (text != null) Editor.Text = text; // before the handler below, so that it does not count as an edit
        Editor.TextChanged += (_, _) =>
        {
            if (IsDirty) return;
            IsDirty = true;
            Raise();
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) => CaretMoved?.Invoke(this, EventArgs.Empty);
        Loaded += (_, _) => Editor.Focus();
    }

    // ───────────────────────────── running queries ─────────────────────────────

    /// <summary>Runs the selection, or the full script if there is no selection.</summary>
    public Task ExecuteAsync(RunMode mode = RunMode.Normal)
    {
        var hasSelection = Editor.SelectionLength > 0;
        var script = hasSelection ? SelectedSql : Editor.Text;
        var lineOffset = hasSelection ? Editor.Document.GetLineByOffset(Editor.SelectionStart).LineNumber - 1 : 0;
        if (hasSelection) _nextWords[script] = SqlPlace.NextWord(Editor.Text, Editor.SelectionStart + Editor.SelectionLength);
        else _nextWords.Remove(script);
        return Results.RunAsync(script, lineOffset, mode: mode);
    }

    /// <summary>
    /// The highlighted text. For a box (Alt+drag), it has one line for each line of the box. Editor.SelectedText also has all the text
    /// between the first and the last corner, thus F5 would run SQL that is not highlighted.
    /// </summary>
    private string SelectedSql => string.Join(Environment.NewLine, Editor.TextArea.Selection.Segments.Select(s => Editor.Document.GetText(s)));

    public async Task ChangeDatabaseAsync(string database)
    {
        await Results.ChangeDatabaseAsync(database);
        _smartAssist.Recheck(); // the app checks the names against the database of the tab
    }

    private readonly SmartAssist _smartAssist;

    private void GoToLine(int line)
    {
        line = Math.Min(line, Editor.Document.LineCount);
        Editor.TextArea.Caret.Line = line;
        Editor.TextArea.Caret.Column = 1;
        Editor.ScrollToLine(line);
        Editor.Focus();
    }

    /// <summary>For each selection that ran: the word after it. If a different word follows now, the statement changed.</summary>
    private readonly Dictionary<string, string> _nextWords = new();

    /// <summary>If the SQL is only a part of the text, the method selects it. Then F5 runs the same SQL again.</summary>
    public bool ShowSql(string sql)
    {
        if (SqlPlace.Find(Editor.Text, sql, _nextWords.GetValueOrDefault(sql, "")) is not { } place) return false;
        if (place.Length == Editor.Text.Trim().Length) return true;
        Editor.Select(place.Start, place.Length);
        var line = Editor.Document.GetLineByOffset(place.Start).LineNumber;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Editor.ScrollToLine(line)); // after the tab is in front
        return true;
    }

    public void ToggleResults() => ResultsArea.Toggle();

    public void FocusContent() => Editor.Focus();

    // ───────────────────────────── files ─────────────────────────────

    /// <summary>The SQL to open in the query builder: the selection, or the statement at the cursor, with its variables.</summary>
    public ScriptQuery BuilderSource()
    {
        if (Editor.TextArea.Selection is RectangleSelection)
        {
            var above = Editor.Document.GetText(0, Editor.Document.GetLineByOffset(Editor.SelectionStart).Offset); // it can have the variables
            return SqlImport.QueryAt(above + SelectedSql, above.Length, SelectedSql.Length);
        }
        return Editor.SelectionLength > 0
            ? SqlImport.QueryAt(Editor.Text, Editor.SelectionStart, Editor.SelectionLength)
            : SqlImport.QueryAt(Editor.Text, Editor.CaretOffset, 0);
    }

    public void InsertText(string text)
    {
        Editor.Document.Insert(Editor.CaretOffset, text);
        Editor.Focus();
    }

    public bool Save(bool saveAs)
    {
        if (SqlFile.Save(this, _file, Title, Editor.Text, saveAs) is not { } saved) return false;
        if (saved.Path != FilePath) _name.Forget(); // the tab shows the name of its new file
        _file = saved;
        IsDirty = false;
        Raise();
        return true;
    }

    public void Rename(string name)
    {
        _name.Give(name);
        Raise();
    }

    /// <summary>
    /// The unsaved query for the recovery copy: its details without the SQL, and a snapshot of the text, which a different thread can read. Null
    /// if there are no changes, or if the SQL is too long for the copy.
    /// </summary>
    public (UnsavedQuery Details, ITextSource Text)? Unsaved => !IsDirty || Editor.Document.TextLength > RunRecord.MaxSqlLength ? null
        : (new UnsavedQuery(Session.Server, Session.UserLabel, Database, _number, _name.Given, _file?.Path, _file?.Written, Sql: ""),
            Editor.Document.CreateSnapshot());

    /// <summary>The text came from the recovery copy. It is not saved, thus a close must ask.</summary>
    public void MarkRecovered(string? name)
    {
        if (name != null) _name.Give(name);
        IsDirty = true;
        Raise();
    }

    public bool HasUnsavedWork => IsDirty || Results.IsRunning || Results.HasOpenTransaction;

    /// <summary>Asks to stop a query that runs, to roll back an open transaction, and to save changes. Returns false if the user cancelled.</summary>
    public bool ConfirmClose()
    {
        var owner = Window.GetWindow(this);
        if (Results.IsRunning)
        {
            if (!ThemedDialog.Confirm(owner, DialogKind.Warning, $"{Title} is still running",
                    "Closing it cancels the query. An open transaction is rolled back.", "Cancel query and close", "Keep running"))
                return false;
        }
        else if (Results.HasOpenTransaction &&
                 !ThemedDialog.ConfirmKeeping(owner, DialogKind.Warning, $"Close {Title}?",
                     "This tab has an open transaction. Closing it rolls it back.", "Close", "Keep open"))
            return false;

        if (!IsDirty) return true;
        return ThemedDialog.Ask(owner, DialogKind.Question, $"Save changes to {Title}?",
                   "Your edits will be lost if you don't save them.", "Save", "Don't save") switch
        {
            DialogChoice.Primary => Save(saveAs: false),
            DialogChoice.Secondary => true,
            _ => false
        };
    }

    public void Dispose()
    {
        _events.Dispose();
        Results.Dispose();
    }

    private void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
}
