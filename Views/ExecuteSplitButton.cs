using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LeanSQL.Services;
using LeanSQL.Services.Plans;

namespace LeanSQL.Views;

/// <summary>
/// Execute as a split button. The main part runs the script normally (F5). The ▾ part opens a menu. The menu runs the script with the
/// Performance Analyzer or with the detailed analyzer, or shows only the estimated plan. The main toolbar and the
/// SQL pane of Visual Query use this button. No mode stays on: each menu selection is only for that run.
/// </summary>
public sealed class ExecuteSplitButton : StackPanel
{
    private readonly Button _main;
    private readonly Button _more;
    private Subscriptions? _events;
    private bool _compact;

    /// <summary>A run request, in this mode.</summary>
    public event EventHandler<RunMode>? Run;

    /// <summary>The tooltip text of the main part, which tells what Execute does here.</summary>
    public string Description { get; set; } = "Execute";

    public ExecuteSplitButton()
    {
        Orientation = Orientation.Horizontal;
        _main = new Button { Content = "▶ Execute", Margin = new Thickness(0, 0, 1, 0) };
        _more = new Button { Content = "▾", Margin = new Thickness(0), Padding = new Thickness(7, 4, 7, 4), ToolTip = "More ways to run: Performance Analyzer, estimated plan" };
        _main.SetResourceReference(StyleProperty, "AccentToolButton");
        _more.SetResourceReference(StyleProperty, "AccentToolButton");
        _main.Click += (_, _) => Run?.Invoke(this, RunMode.Normal);
        _more.Click += (_, _) => OpenMenu();
        Children.Add(_main);
        Children.Add(_more);

        // Tooltips and the menu show the current shortcuts. Listen for changes only while the button is on the screen.
        Loaded += (_, _) =>
        {
            _events?.Dispose();
            _events = new Subscriptions().OnShortcutsChanged((_, _) => ShowShortcuts());
            ShowShortcuts();
        };
        Unloaded += (_, _) => _events?.Dispose();
    }

    /// <summary>The smaller look for the SQL pane of Visual Query.</summary>
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            if (!value) return;
            foreach (var b in new[] { _main, _more })
            {
                b.MinHeight = 24;
                b.FontSize = 12;
            }
            _main.Padding = new Thickness(10, 2, 10, 2);
            _more.Padding = new Thickness(6, 2, 6, 2);
        }
    }

    private void ShowShortcuts() => _main.ToolTip = KeyBindings.Tip(Description, AppCommand.Execute);

    private void OpenMenu()
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.Bottom };
        foreach (var choice in RunModes.Choices)
        {
            if (choice.Mode == RunMode.EstimatedPlan) menu.Items.Add(new Separator()); // the mode that does not run the script
            menu.Items.Add(MenuEntry(choice));
        }
        menu.IsOpen = true;
    }

    private MenuItem MenuEntry(RunChoice choice)
    {
        var header = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        header.Children.Add(new TextBlock
        {
            Text = KeyBindings.Info(choice.Command).Name,
            FontWeight = choice.Mode == RunMode.Normal ? FontWeights.SemiBold : FontWeights.Normal
        });
        if (choice.Detail != null)
        {
            var sub = new TextBlock { Text = choice.Detail, FontSize = 11.5, MaxWidth = 340, TextWrapping = TextWrapping.Wrap };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Lean.MutedBrush");
            header.Children.Add(sub);
        }
        var item = new MenuItem { Header = header, InputGestureText = KeyBindings.Text(choice.Command) };
        item.Click += (_, _) => Run?.Invoke(this, choice.Mode);
        return item;
    }
}
