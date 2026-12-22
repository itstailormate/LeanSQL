using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LeanSQL.Builder;
using LeanSQL.Builder.Import;
using LeanSQL.Services;

namespace LeanSQL.Views.Builder;

/// <summary>The choices of the APPLY dialog. The caller applies them.</summary>
/// <param name="ColumnsKnown">False if the app could not read the columns of the function.</param>
public sealed record ApplyEdit(ApplyKind Kind, SourceCall Call, IReadOnlyList<BuilderColumn> Columns, bool ColumnsKnown);

/// <summary>
/// Adds or edits an APPLY of a function call. The user types the call as SQL. The dialog reads it after the typing stops, and
/// shows its columns or the reason why the builder cannot use it.
/// </summary>
public partial class ApplyDialog : Window
{
    private readonly ServerSession _session;
    private readonly string _database;
    private readonly QueryBlock _block;
    private readonly BuilderTable? _existing;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private int _version; // a catalog read can end after the user changed the text
    private SourceCall? _call;
    private IReadOnlyList<BuilderColumn> _columns = Array.Empty<BuilderColumn>();
    private bool _known;
    private ApplyEdit? _edit;
    private bool _remove;

    private ApplyDialog(ServerSession session, string database, QueryBlock block, BuilderTable? existing)
    {
        InitializeComponent();
        Theme.Attach(this);
        _session = session;
        _database = database;
        _block = block;
        _existing = existing;

        (existing?.Apply == ApplyKind.Outer ? KindOuter : KindCross).IsChecked = true;
        RemoveButton.Visibility = existing != null ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.Content = existing != null ? "Apply" : "Add";

        SqlEditor.Configure(CallEditor);
        CallEditor.Text = existing != null ? TextOf(existing) : Example(block);
        CallEditor.TextChanged += (_, _) => TextChanged();
        _timer.Tick += (_, _) => _ = ReadAsync();
        Loaded += (_, _) =>
        {
            CallEditor.Focus();
            if (existing == null) CallEditor.SelectAll();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _version++;
        };
        _ = ReadAsync();
    }

    /// <summary>
    /// Shows the dialog for a new APPLY in <paramref name="block"/>, or for <paramref name="existing"/>. Edit is null if the user
    /// cancelled or selected Remove.
    /// </summary>
    public static (ApplyEdit? Edit, bool Remove) Show(Window? owner, ServerSession session, string database, QueryBlock block,
        BuilderTable? existing)
    {
        var dlg = new ApplyDialog(session, database, block, existing);
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
        return (dlg._edit, dlg._remove);
    }

    /// <summary>The call as SQL. VALUES has its column names after the alias. Thus, the alias must be there too.</summary>
    private static string TextOf(BuilderTable table)
    {
        var call = table.Call!;
        return call.AliasColumns.Count == 0
            ? call.Text()
            : $"{call.Text()} AS {SqlGenerator.Name(table.Alias)} ({string.Join(", ", call.AliasColumns.Select(SqlGenerator.Name))})";
    }

    /// <summary>STRING_SPLIT on the first text column of the block, as a start for a new call.</summary>
    private static string Example(QueryBlock block)
    {
        var columns = block.AllColumns().ToList();
        var column = columns.FirstOrDefault(c => c.Table.Column(c.Column)?.Type.Contains("char", StringComparison.OrdinalIgnoreCase) == true)
            ?? columns.FirstOrDefault();
        return $"STRING_SPLIT({(column != null ? SqlGenerator.Column(column) : "column")}, ',')";
    }

    // ───────────────────────────── reading the call ─────────────────────────────

    private void TextChanged()
    {
        _version++;
        _call = null;
        ApplyButton.IsEnabled = false;
        _timer.Stop();
        _timer.Start();
    }

    private async Task ReadAsync()
    {
        _timer.Stop();
        var version = ++_version;
        _call = null;
        ApplyButton.IsEnabled = false;

        SourceCall call;
        IReadOnlyList<BuilderColumn>? columns;
        (string? Database, string Schema, string Name)? function;
        try
        {
            call = SqlImport.ParseCall(CallEditor.Text, _block, _existing, out columns, out function);
        }
        catch (ImportException ex)
        {
            ShowColumns(ex.Message, "Lean.ErrorBrush");
            return;
        }

        if (columns == null && function is { } f)
        {
            ShowColumns($"Reading the columns of {call.Name}…", "Lean.MutedBrush");
            columns = await BuilderCatalog.ColumnsOf(_session)(f.Database ?? _database, f.Schema, f.Name);
            if (version != _version) return;
        }

        // The columns that the canvas shows now are better than no columns.
        _known = columns != null;
        _columns = columns ?? (_existing?.Call?.Name == call.Name ? _existing.Columns : Array.Empty<BuilderColumn>());
        _call = call;
        ApplyButton.IsEnabled = true;
        if (_known) ShowColumns(string.Join("  ·  ", _columns.Select(c => $"{c.Name} {c.Type}".Trim())), "Lean.TextBrush");
        else ShowColumns($"LeanSQL can't read the columns of {call.Name}: it doesn't exist, or your login can't see it. " +
                         "You can still add it, and use its columns in calculated columns and SQL conditions.", "Lean.WarningBrush");
    }

    private void ShowColumns(string text, string brush)
    {
        ColumnsText.Text = text;
        ColumnsText.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    // ───────────────────────────── buttons ─────────────────────────────

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_call == null) return;
        _edit = new ApplyEdit(KindOuter.IsChecked == true ? ApplyKind.Outer : ApplyKind.Cross, _call, _columns, _known);
        Close();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        _remove = true;
        Close();
    }
}
