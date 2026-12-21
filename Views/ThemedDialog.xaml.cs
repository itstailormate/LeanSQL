using System.Windows;
using System.Windows.Controls;
using LeanSQL.Services;

namespace LeanSQL.Views;

public enum DialogKind { Question, Info, Warning, Error }

/// <summary>Which button closed a <see cref="ThemedDialog"/>. Closing the window counts as Cancel.</summary>
public enum DialogChoice { Primary, Secondary, Cancel }

/// <summary>LeanSQL's replacement for MessageBox: same palette as the rest of the app, plain-English buttons.</summary>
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

    /// <summary>Buttons are laid out left to right; the primary one goes last (right) and answers Enter.</summary>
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

    /// <summary>Up to three answers, e.g. Save / Don't save / Cancel.</summary>
    public static DialogChoice Ask(Window? owner, DialogKind kind, string heading, string message,
        string primary, string? secondary = null, string cancel = "Cancel")
    {
        var dlg = new ThemedDialog(kind, heading, message);
        dlg.AddButton(cancel, DialogChoice.Cancel, isPrimary: false, isCancel: true);
        if (secondary != null) dlg.AddButton(secondary, DialogChoice.Secondary, isPrimary: false, isCancel: false);
        dlg.AddButton(primary, DialogChoice.Primary, isPrimary: true, isCancel: false);
        return dlg.ShowFor(owner);
    }

    /// <summary>A yes/no question; true when the primary button was chosen.</summary>
    public static bool Confirm(Window? owner, DialogKind kind, string heading, string message,
        string confirm, string cancel = "Cancel") =>
        Ask(owner, kind, heading, message, confirm, null, cancel) == DialogChoice.Primary;

    /// <summary>
    /// A yes/no question where the safe answer is the highlighted one: <paramref name="keep"/> is the accent button on the
    /// right and answers Enter and Esc; <paramref name="confirm"/> is a plain button. True when <paramref name="confirm"/>
    /// was chosen. For "Close / Keep open"-style questions, where the blue button mustn't be the one that loses work.
    /// </summary>
    public static bool ConfirmKeeping(Window? owner, DialogKind kind, string heading, string message, string confirm, string keep)
    {
        var dlg = new ThemedDialog(kind, heading, message);
        dlg.AddButton(confirm, DialogChoice.Primary, isPrimary: false, isCancel: false);
        dlg.AddButton(keep, DialogChoice.Cancel, isPrimary: true, isCancel: true);
        return dlg.ShowFor(owner) == DialogChoice.Primary;
    }

    /// <summary>Asks for a line of text; null if cancelled.</summary>
    public static string? AskText(Window? owner, string heading, string message, string initial)
    {
        var dlg = new ThemedDialog(DialogKind.Question, heading, message);
        dlg.Input.Text = initial;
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
