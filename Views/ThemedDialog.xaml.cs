using System.Windows;
using System.Windows.Controls;
using LeanSQL.Services;

namespace LeanSQL.Views;

public enum DialogKind { Question, Info, Warning, Error }

/// <summary>The button that closed a <see cref="ThemedDialog"/>. A close of the window counts as Cancel.</summary>
public enum DialogChoice { Primary, Secondary, Cancel }

/// <summary>
/// The LeanSQL replacement for MessageBox: the same palette as the other parts of the app, with buttons in plain
/// English.
/// </summary>
public partial class ThemedDialog : Window
{
    private DialogChoice _choice = DialogChoice.Cancel;

    private ThemedDialog(DialogKind kind, string heading, string message)
    {
        InitializeComponent();
        Theme.Attach(this);
        Heading.Text = heading;
        Message.Text = message;
        Message.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;

        var (glyph, background, foreground) = kind switch
        {
            DialogKind.Error => ("!", "Lean.ErrorBrush", "Lean.OnAccentBrush"),
            DialogKind.Warning => ("!", "Lean.BusyBrush", "Lean.OnAccentBrush"),
            DialogKind.Info => ("i", "Lean.AccentBrush", "Lean.OnAccentBrush"),
            _ => ("?", "Lean.AccentBrush", "Lean.OnAccentBrush")
        };
        BadgeGlyph.Text = glyph;
        Badge.SetResourceReference(Border.BackgroundProperty, background);
        BadgeGlyph.SetResourceReference(TextBlock.ForegroundProperty, foreground);
    }

    /// <summary>The buttons go from left to right. The primary button is last (right) and answers Enter.</summary>
    private void AddButton(string label, DialogChoice choice, bool isPrimary, bool isCancel)
    {
        var button = new Button
        {
            Content = label,
            Style = (Style)FindResource(isPrimary ? "AccentToolButton" : "ToolButton"),
            MinWidth = 84,
            IsDefault = isPrimary,
            IsCancel = isCancel
        };
        button.Click += (_, _) =>
        {
            _choice = choice;
            Close();
        };
        ButtonRow.Children.Add(button);
    }

    // ───────────────────────────── API ─────────────────────────────

    /// <summary>A maximum of three answers, for example Save / Don't save / Cancel.</summary>
    public static DialogChoice Ask(Window? owner, DialogKind kind, string heading, string message,
        string primary, string? secondary = null, string cancel = "Cancel")
    {
        var dlg = new ThemedDialog(kind, heading, message);
        dlg.AddButton(cancel, DialogChoice.Cancel, isPrimary: false, isCancel: true);
        if (secondary != null) dlg.AddButton(secondary, DialogChoice.Secondary, isPrimary: false, isCancel: false);
        dlg.AddButton(primary, DialogChoice.Primary, isPrimary: true, isCancel: false);
        return dlg.ShowFor(owner);
    }

    /// <summary>A yes/no question. Returns true if the user selected the primary button.</summary>
    public static bool Confirm(Window? owner, DialogKind kind, string heading, string message,
        string confirm, string cancel = "Cancel") =>
        Ask(owner, kind, heading, message, confirm, null, cancel) == DialogChoice.Primary;

    /// <summary>
    /// A yes/no question where the safe answer is the highlighted answer. <paramref name="keep"/> is the accent button on the
    /// right, and answers Enter and Esc. <paramref name="confirm"/> is a plain button. Returns true if the user
    /// selected <paramref name="confirm"/>.
    /// Use this for "Close / Keep open" questions, where the blue button must not be the button that loses work.
    /// </summary>
    public static bool ConfirmKeeping(Window? owner, DialogKind kind, string heading, string message, string confirm, string keep)
    {
        var dlg = new ThemedDialog(kind, heading, message);
        dlg.AddButton(confirm, DialogChoice.Primary, isPrimary: false, isCancel: false);
        dlg.AddButton(keep, DialogChoice.Cancel, isPrimary: true, isCancel: true);
        return dlg.ShowFor(owner) == DialogChoice.Primary;
    }

    /// <summary>Asks for a line of text. Returns null if the user cancelled.</summary>
    /// <param name="maxLength">The maximum number of characters that the user can type. 0 is no limit.</param>
    public static string? AskText(Window? owner, string heading, string message, string initial, int maxLength = 0)
    {
        var dlg = new ThemedDialog(DialogKind.Question, heading, message);
        dlg.Input.Text = initial;
        dlg.Input.MaxLength = maxLength;
        dlg.Input.Visibility = Visibility.Visible;
        dlg.Loaded += (_, _) =>
        {
            dlg.Input.Focus();
            dlg.Input.SelectAll();
        };
        dlg.AddButton("Cancel", DialogChoice.Cancel, isPrimary: false, isCancel: true);
        dlg.AddButton("OK", DialogChoice.Primary, isPrimary: true, isCancel: false);
        return dlg.ShowFor(owner) == DialogChoice.Primary ? dlg.Input.Text : null;
    }

    /// <summary>A notice with a single OK button.</summary>
    public static void Notify(Window? owner, DialogKind kind, string heading, string message)
    {
        var dlg = new ThemedDialog(kind, heading, message);
        dlg.AddButton("OK", DialogChoice.Primary, isPrimary: true, isCancel: true);
        dlg.ShowFor(owner);
    }

    private DialogChoice ShowFor(Window? owner)
    {
        owner ??= Application.Current.MainWindow;
        if (owner is { IsVisible: true } && !ReferenceEquals(owner, this)) Owner = owner;
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowDialog();
        return _choice;
    }
}
