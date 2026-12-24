using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LeanSQL.Services;
using LeanSQL.Services.History;

namespace LeanSQL.Views;

public partial class SettingsWindow : Window
{
    /// <summary>
    /// The approximate memory for each row: 12 text columns of approximately 15 characters each (refer to the sizing
    /// notes in the README).
    /// </summary>
    private const double TypicalBytesPerRow = 800;

    public SettingsWindow()
    {
        InitializeComponent();
        Theme.Attach(this);
        RowLimitBox.Text = App.Settings.MaxRowsPerResult.ToString(CultureInfo.InvariantCulture);
        DefaultTopBox.Text = App.Settings.DefaultTop.ToString(CultureInfo.InvariantCulture);
        HistoryBox.IsChecked = App.Settings.KeepHistory;
        HistoryRunsBox.Text = App.Settings.HistoryRuns.ToString(CultureInfo.InvariantCulture);
        UpdateClearButton();
        var events = new Subscriptions().OnHistoryChanged((_, _) => UpdateClearButton()); // a run can end while this window is open
        Closed += (_, _) => events.Dispose();
        LayoutCommentBox.IsChecked = App.Settings.BuilderLayoutComment;
        SmartAssistBox.IsChecked = App.Settings.SmartAssist;
        SmartAssistNamesBox.IsChecked = App.Settings.SmartAssistNames;
        SmartAssistSyntaxBox.IsChecked = App.Settings.SmartAssistSyntax;
        SmartAssistOptions.IsEnabled = App.Settings.SmartAssist;
        AutocompleteBox.IsChecked = App.Settings.Autocomplete;
        FunctionHelpBox.IsChecked = App.Settings.FunctionHelp;
        CompareAcrossBox.IsChecked = App.Settings.CompareAcrossSqlChanges;
        OrganizerFilterBox.IsChecked = App.Settings.OrganizerFilter;
        GuessLinksBox.IsChecked = App.Settings.AnalysisGuessLinks;
        GuessLinksInBox.ItemsSource = new[]
        {
            new { Value = GuessLinksIn.Both, Text = "Both" },
            new { Value = GuessLinksIn.AroundATable, Text = "Around a table" },
            new { Value = GuessLinksIn.WholeDatabase, Text = "Whole database" },
        };
        GuessLinksInBox.SelectedValue = App.Settings.AnalysisGuessLinksIn;
        GuessSamePrefixBox.IsChecked = App.Settings.AnalysisGuessSamePrefix;
        NotifyBox.ItemsSource = new[]
        {
            new { Mode = NotifyMode.InBackground, Text = "When I'm not looking at it" },
            new { Mode = NotifyMode.Always, Text = "Always" },
            new { Mode = NotifyMode.Never, Text = "Never" }
        };
        NotifyBox.SelectedValue = App.Settings.NotifyWhenDone;
        _shortcuts = KeyBindings.All.ToDictionary(c => c.Command, c => KeyBindings.For(c.Command).ToList());
        BuildShortcutRows();
    }

    /// <summary>Accepts "200000", "200 000", "200,000", "200.000" or "200k".</summary>
    private static int? ParseRows(string text)
    {
        var s = new string(text.Where(c => !char.IsWhiteSpace(c) && c is not (',' or '.' or '_' or '\'')).ToArray());
        var thousands = s.EndsWith("k", StringComparison.OrdinalIgnoreCase);
        if (thousands) s = s[..^1];
        return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= int.MaxValue / 1000
            ? (thousands ? n * 1000 : n)
            : null;
    }

    private void RowLimitBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var rows = ParseRows(RowLimitBox.Text);
        if (rows is not { } n || n < AppSettings.MinRowLimit || n > AppSettings.MaxRowLimit)
        {
            EstimateText.Text = "";
            ErrorText.Text = $"Enter a number between {AppSettings.MinRowLimit:N0} and {AppSettings.MaxRowLimit:N0}.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        var megabytes = n * TypicalBytesPerRow / (1024 * 1024);
        EstimateText.Text = $"{n:N0} rows ≈ up to {megabytes:N0} MB per result set for a typical 12-column text table; " +
                            "less when values repeat, as repeated values are stored once.";
    }

    /// <summary>The value of the TOP box. Null if it is not a number in the permitted range.</summary>
    private int? DefaultTop => ParseRows(DefaultTopBox.Text) is { } n and >= 1 and <= AppSettings.MaxDefaultTop ? n : null;

    private void DefaultTopBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        DefaultTopError.Text = $"Enter a number between 1 and {AppSettings.MaxDefaultTop:N0}.";
        DefaultTopError.Visibility = DefaultTop == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SmartAssistBox_Click(object sender, RoutedEventArgs e) => SmartAssistOptions.IsEnabled = SmartAssistBox.IsChecked == true;

    private void Preset_Click(object sender, RoutedEventArgs e) =>
        RowLimitBox.Text = (string)((Button)sender).Tag;

    // ───────────────────────────── history ─────────────────────────────

    /// <summary>The number of runs to keep. Null if it is not a number in the permitted range.</summary>
    private int? HistoryRuns => ParseRows(HistoryRunsBox.Text) is { } n and >= 1 and <= AppSettings.MaxHistoryRuns ? n : null;

    private void HistoryRunsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        HistoryRunsError.Text = $"Enter a number between 1 and {AppSettings.MaxHistoryRuns}.";
        HistoryRunsError.Visibility = HistoryRuns == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static int SavedRuns() => RunHistory.Current.Read().Runs.Count(r => r.Outcome != RunOutcome.Running);

    /// <summary>The button is off if there is nothing to delete. A file that the app cannot read now can contain runs.</summary>
    private void UpdateClearButton() => ClearHistoryButton.IsEnabled = SavedRuns() > 0 || RunHistory.Current.Read().Problem != null;

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (ThemedDialog.ConfirmKeeping(this, DialogKind.Question, "Delete all saved runs?",
                "You can't undo this. Open tabs and saved files stay as they are.", "Delete", "Keep"))
            ClearHistory();
    }

    private void ClearHistory()
    {
        if (RunHistory.Current.Clear() is { } problem)
            ThemedDialog.Notify(this, DialogKind.Warning, "Couldn't delete the history", problem);
    }

    /// <summary>
    /// The user switches the history off: asks what to do with the saved runs. Null: the user cancelled, and the settings stay open.
    /// </summary>
    private bool? AskToDeleteRuns()
    {
        var saved = SavedRuns();
        if (!App.Settings.KeepHistory || HistoryBox.IsChecked == true || saved == 0) return false;
        return ThemedDialog.Ask(this, DialogKind.Question, "Delete the saved runs too?",
                $"New runs won't be saved any more. The history still has {saved} saved {(saved == 1 ? "run" : "runs")}.",
                "Keep them", "Delete them") switch
            {
                DialogChoice.Primary => false,
                DialogChoice.Secondary => true,
                _ => null
            };
    }

    // ───────────────────────────── save ─────────────────────────────

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ParseRows(RowLimitBox.Text) is not { } n || n < AppSettings.MinRowLimit || n > AppSettings.MaxRowLimit)
        {
            GoTo(RowLimitBox);
            return;
        }

        if (DefaultTop is not { } top)
        {
            GoTo(DefaultTopBox);
            return;
        }

        if (HistoryBox.IsChecked == true && HistoryRuns == null)
        {
            GoTo(HistoryRunsBox);
            return;
        }

        if (AskToDeleteRuns() is not { } deleteRuns) return;

        App.Settings.MaxRowsPerResult = n;
        App.Settings.DefaultTop = top;
        App.Settings.KeepHistory = HistoryBox.IsChecked == true;
        if (HistoryRuns is { } runs) App.Settings.HistoryRuns = runs;
        App.Settings.BuilderLayoutComment = LayoutCommentBox.IsChecked == true;
        App.Settings.SmartAssist = SmartAssistBox.IsChecked == true;
        App.Settings.SmartAssistNames = SmartAssistNamesBox.IsChecked == true;
        App.Settings.SmartAssistSyntax = SmartAssistSyntaxBox.IsChecked == true;
        App.Settings.Autocomplete = AutocompleteBox.IsChecked == true;
        App.Settings.FunctionHelp = FunctionHelpBox.IsChecked == true;
        App.Settings.CompareAcrossSqlChanges = CompareAcrossBox.IsChecked == true;
        App.Settings.OrganizerFilter = OrganizerFilterBox.IsChecked == true;
        App.Settings.AnalysisGuessLinks = GuessLinksBox.IsChecked == true;
        if (GuessLinksInBox.SelectedValue is GuessLinksIn guessIn) App.Settings.AnalysisGuessLinksIn = guessIn;
        App.Settings.AnalysisGuessSamePrefix = GuessSamePrefixBox.IsChecked == true;
        if (NotifyBox.SelectedValue is NotifyMode notify) App.Settings.NotifyWhenDone = notify;
        KeyBindings.Apply(_shortcuts.ToDictionary(p => p.Key, p => (IReadOnlyList<Shortcut>)p.Value)); // also saves the settings
        App.Settings.Save();
        if (deleteRuns) ClearHistory(); // after the save: a run that ends now does not write the file again
        RunHistory.Current.ApplySettings();
        DialogResult = true;
    }

    /// <summary>Shows the box with a wrong value. It can be on a tab that is not open.</summary>
    private void GoTo(TextBox box)
    {
        DependencyObject? parent = box;
        while (parent is not (null or TabItem)) parent = LogicalTreeHelper.GetParent(parent);
        if (parent is TabItem tab) tab.IsSelected = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => // a box can get the focus only after its tab is on the screen
        {
            box.Focus();
            box.SelectAll();
        });
    }

    // ───────────────────────────── keyboard shortcuts ─────────────────────────────

    private readonly Dictionary<AppCommand, List<Shortcut>> _shortcuts;
    private readonly List<(AppCommand Command, int Slot, ShortcutBox Box)> _boxes = new();

    /// <summary>One row for each command, below its group: the name, two shortcut boxes, and reset.</summary>
    private void BuildShortcutRows()
    {
        foreach (var group in KeyBindings.All.GroupBy(c => c.Group))
        {
            var heading = new TextBlock { Text = group.Key.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Lean.SubtleTextBrush");
            ShortcutsPanel.Children.Add(heading);

            foreach (var info in group)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                for (var slot = 0; slot < KeyBindings.Slots; slot++)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                    var box = new ShortcutBox { Margin = new Thickness(6, 0, 0, 0), FontSize = 12 };
                    var (command, index) = (info.Command, slot);
                    box.Captured += (_, pressed) => Capture(command, index, pressed);
                    Grid.SetColumn(box, slot + 1);
                    row.Children.Add(box);
                    _boxes.Add((command, slot, box));
                }
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var name = new TextBlock { Text = info.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                row.Children.Add(name);
                var reset = new Button
                {
                    Content = "↺",
                    Style = (Style)FindResource("IconButton"),
                    Margin = new Thickness(6, 0, 0, 0),
                    ToolTip = $"Back to the built-in shortcut ({string.Join(" / ", info.Defaults)})"
                };
                reset.Click += (_, _) =>
                {
                    _shortcuts[info.Command] = info.Defaults.ToList();
                    ShowShortcutMessage(null);
                    RefreshShortcutBoxes();
                };
                Grid.SetColumn(reset, KeyBindings.Slots + 1);
                row.Children.Add(reset);
                ShortcutsPanel.Children.Add(row);
            }
        }
        RefreshShortcutBoxes();
    }

    private void RefreshShortcutBoxes()
    {
        foreach (var (command, slot, box) in _boxes)
            box.SetShortcut(slot < _shortcuts[command].Count ? _shortcuts[command][slot] : null);
    }

    /// <summary>
    /// A shortcut that the user pushed in a box. The box refuses an editing key. If a different command has the shortcut,
    /// the box asks and then moves it here. Thus, two commands never share a shortcut.
    /// </summary>
    private void Capture(AppCommand command, int slot, Shortcut? pressed)
    {
        var list = _shortcuts[command];
        ShowShortcutMessage(null);
        if (pressed is not { } shortcut)
        {
            if (slot < list.Count) list.RemoveAt(slot);
            RefreshShortcutBoxes();
            return;
        }
        if (KeyBindings.WhyNot(shortcut) is { } reason)
        {
            ShowShortcutMessage(reason);
            return;
        }
        if (list.Contains(shortcut)) return;

        var other = _shortcuts.FirstOrDefault(p => p.Key != command && p.Value.Contains(shortcut));
        if (other.Value != null)
        {
            var otherName = KeyBindings.Info(other.Key).Name;
            if (!ThemedDialog.Confirm(this, DialogKind.Question, $"{shortcut} is already “{otherName}”",
                    $"Use {shortcut} for “{KeyBindings.Info(command).Name}” instead? “{otherName}” loses it.", "Use it here", "Keep it there"))
                return;
            other.Value.Remove(shortcut);
        }

        if (slot < list.Count) list[slot] = shortcut;
        else list.Add(shortcut);
        RefreshShortcutBoxes();
    }

    private void ShowShortcutMessage(string? text)
    {
        ShortcutMessage.Text = text ?? "";
        ShortcutMessage.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ResetAllShortcuts_Click(object sender, RoutedEventArgs e)
    {
        foreach (var info in KeyBindings.All) _shortcuts[info.Command] = info.Defaults.ToList();
        ShowShortcutMessage(null);
        RefreshShortcutBoxes();
    }
}
