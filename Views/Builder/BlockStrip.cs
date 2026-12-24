using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LeanSQL.Builder;

namespace LeanSQL.Views.Builder;

/// <summary>
/// The strip above the builder canvas: CTE chips (WITH), the parts of the result with their set
/// operators, and all subselects. Click a chip to open its block. Drag a CTE chip onto a canvas
/// to use it. Right-click to rename or remove.
/// </summary>
public sealed class BlockStrip
{
    private readonly Panel _panel;
    private QueryBlock? _pressed;
    private Point _pressPoint;

    public BlockStrip(Panel panel) => _panel = panel;

    public event EventHandler<QueryBlock>? OpenRequested;
    public event EventHandler<QueryBlock>? RenameRequested;
    public event EventHandler<QueryBlock>? RemoveRequested;

    /// <summary>"Run in isolation", or its preview.</summary>
    public event EventHandler<(QueryBlock Block, bool Preview)>? RunAloneRequested;

    /// <summary>"Open as its own Visual Query".</summary>
    public event EventHandler<QueryBlock>? OpenAsOwnRequested;

    /// <summary>"+ Part": adds a part to the result.</summary>
    public event EventHandler? AddPartRequested;

    /// <summary>"+ Subselect": adds one to the block that the user edits (the owner puts it on the canvas).</summary>
    public event EventHandler? AddSubselectRequested;

    /// <summary>"+ Apply": adds a function call with APPLY to the block that the user edits.</summary>
    public event EventHandler? AddApplyRequested;

    /// <summary>"+ From another query…": adds a copy of a different Visual Query.</summary>
    public event EventHandler? BringInRequested;

    public void Render(Query query, QueryBlock current)
    {
        var items = _panel.Children;
        items.Clear();

        items.Add(StripLabel("WITH"));
        foreach (var cte in query.Ctes) items.Add(Chip(query, cte, current));
        items.Add(StripButton("+ CTE", "Add a common table expression (WITH …)", () => Open(query.AddCte())));
        items.Add(StripSeparator());

        items.Add(StripLabel("RESULT"));
        for (var i = 0; i < query.Parts.Count; i++)
        {
            if (i > 0) items.Add(SetOperatorButton(query, i - 1));
            items.Add(Chip(query, query.Parts[i], current));
        }
        items.Add(StripButton("+ Part", "Add a part combined with UNION ALL (change it with the ▾ menu)",
            () => AddPartRequested?.Invoke(this, EventArgs.Empty)));
        items.Add(StripSeparator());

        items.Add(StripLabel("SUBSELECT"));
        foreach (var sub in query.AllBlocks().Where(b => b.Role == BlockRole.Subquery)) items.Add(Chip(query, sub, current));
        items.Add(StripButton("+ Subselect", $"Add an inline SELECT as a source of {query.Label(current)}",
            () => AddSubselectRequested?.Invoke(this, EventArgs.Empty)));

        var apply = StripButton("+ Apply",
            $"Add CROSS APPLY / OUTER APPLY to {query.Label(current)}: OPENJSON, STRING_SPLIT, a table function or VALUES. Add a source first.",
            () => AddApplyRequested?.Invoke(this, EventArgs.Empty));
        apply.IsEnabled = !current.IsRaw && current.Tables.Count > 0;
        ToolTipService.SetShowOnDisabled(apply, true);
        items.Add(apply);

        items.Add(StripSeparator());
        items.Add(StripButton("+ From another query…", "Add a copy of another open Visual Query to this one",
            () => BringInRequested?.Invoke(this, EventArgs.Empty)));
    }

    private void Open(QueryBlock block) => OpenRequested?.Invoke(this, block);

    private static TextBlock StripLabel(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Lean.SubtleTextBrush");
        return label;
    }

    private static Rectangle StripSeparator()
    {
        var line = new Rectangle { Width = 1, Height = 22, Margin = new Thickness(6, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        line.SetResourceReference(Shape.FillProperty, "Lean.LineStrongBrush");
        return line;
    }

    private Button StripButton(string text, string tip, Action click)
    {
        var button = new Button { Content = text, ToolTip = tip, Margin = new Thickness(0, 2, 6, 2), Style = (Style)_panel.FindResource("SmallButton") };
        button.Click += (_, _) => click();
        return button;
    }

    private Button SetOperatorButton(Query query, int index)
    {
        var menu = new ContextMenu();
        foreach (var op in Enum.GetValues<SetOperator>())
        {
            var item = new MenuItem { Header = SqlGenerator.SetOperatorText(op), IsChecked = query.SetOps[index] == op };
            item.Click += (_, _) =>
            {
                query.SetOps[index] = op;
                query.NotifyChanged();
            };
            menu.Items.Add(item);
        }

        Button? button = null;
        button = StripButton(SqlGenerator.SetOperatorText(query.SetOps[index]) + " ▾", "How this part is combined with the ones before it", () =>
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        });
        button.ContextMenu = menu;
        button.FontFamily = (FontFamily)_panel.FindResource("CodeFont");
        button.SetResourceReference(Control.ForegroundProperty, "Syntax.String");
        return button;
    }

    private Border Chip(Query query, QueryBlock block, QueryBlock current)
    {
        var active = block == current;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (block.Role != BlockRole.Part)
            content.Children.Add(TableBox.KindBadge(block.Role == BlockRole.Cte ? SourceKind.Cte : SourceKind.Subquery));
        if (block.IsRaw)
        {
            var kept = new TextBlock { Text = "≡", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Kept as written: edited as SQL" };
            kept.SetResourceReference(TextBlock.ForegroundProperty, "Syntax.String");
            content.Children.Add(kept);
        }
        content.Children.Add(new TextBlock
        {
            Text = query.Label(block),
            FontSize = 12.5,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        });

        var mismatch = block.Role == BlockRole.Part && query.Parts.Count > 1 && block.ColumnCount != query.Parts[0].ColumnCount;
        var count = new TextBlock
        {
            Text = $"{block.ColumnCount} cols",
            FontSize = 11,
            Margin = new Thickness(8, 0, 0, 0),
            FontFamily = (FontFamily)_panel.FindResource("CodeFont"),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = mismatch ? "Every part must return as many columns as Part 1" : null
        };
        count.SetResourceReference(TextBlock.ForegroundProperty, mismatch ? "Lean.ErrorBrush" : "Lean.MutedBrush");
        content.Children.Add(count);

        var chip = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 2, 6, 2),
            Cursor = Cursors.Hand,
            ToolTip = block.Role switch
            {
                BlockRole.Cte => "Click to open · drag onto the canvas to use it · double-click to rename",
                BlockRole.Subquery => $"Subselect in {query.Label(block.Parent!)} · click to open · double-click to rename",
                _ => "Click to open"
            },
            ContextMenu = Menu(query, block)
        };
        chip.SetResourceReference(Border.BackgroundProperty, active ? "Lean.SelectionBrush" : "Lean.RaisedBg");
        chip.SetResourceReference(Border.BorderBrushProperty, active ? "Lean.AccentBrush" : "Lean.LineStrongBrush");

        chip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2 && block.Role != BlockRole.Part)
            {
                _pressed = null;
                RenameRequested?.Invoke(this, block);
                return;
            }
            _pressed = block;
            _pressPoint = e.GetPosition(_panel);
        };
        chip.MouseMove += (_, e) =>
        {
            if (_pressed != block || e.LeftButton != MouseButtonState.Pressed || block.Role != BlockRole.Cte) return;
            var moved = e.GetPosition(_panel) - _pressPoint;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _pressed = null;
            DragDrop.DoDragDrop(chip, new DataObject(typeof(QueryBlock), block), DragDropEffects.Copy);
        };
        chip.MouseLeftButtonUp += (_, e) =>
        {
            if (_pressed != block) return;
            _pressed = null;
            e.Handled = true;
            Open(block);
        };
        return chip;
    }

    private ContextMenu Menu(Query query, QueryBlock block)
    {
        var menu = new ContextMenu();
        void Add(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Open", () => Open(block));
        if (block.Role != BlockRole.Part || query.Parts.Count > 1)
        {
            IsolationMenu.AddTo(menu, () => Isolation.WhyNot(query, block), preview => RunAloneRequested?.Invoke(this, (block, preview)),
                () => OpenAsOwnRequested?.Invoke(this, block));
            menu.Items.Add(new Separator());
        }
        if (block.Role != BlockRole.Part) Add("Rename…", () => RenameRequested?.Invoke(this, block));
        if (block.Role == BlockRole.Cte) Add("Remove CTE", () => RemoveRequested?.Invoke(this, block));
        if (block.Role == BlockRole.Part && query.Parts.Count > 1) Add("Remove part", () => RemoveRequested?.Invoke(this, block));
        if (block.Role == BlockRole.Subquery) Add("Remove subselect", () => RemoveRequested?.Invoke(this, block));
        return menu;
    }
}
