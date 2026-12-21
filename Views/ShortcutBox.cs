using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// A box that records a keyboard shortcut: click it, press the keys. Backspace or Delete clears it,
/// Esc leaves it as it was. Shows the shortcut, or "—" when there is none.
/// </summary>
public sealed class ShortcutBox : TextBox
{
    private Shortcut? _value;

    public ShortcutBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        Cursor = Cursors.Hand;
        ToolTip = "Click, then press the shortcut. Backspace clears it; Esc keeps it.";
        GotKeyboardFocus += (_, _) => Text = "Press keys…";
        LostKeyboardFocus += (_, _) => Show();
        Show();
    }

    /// <summary>A shortcut was pressed (null: cleared). The owner decides whether to keep it and calls <see cref="SetShortcut"/>.</summary>
    public event EventHandler<Shortcut?>? Captured;

    public void SetShortcut(Shortcut? value)
    {
        _value = value;
        if (!IsKeyboardFocused) Show();
    }

    private void Show() => Text = _value?.ToString() ?? "—";

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (e.Key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift) return; // keep Tab moving between boxes
        e.Handled = true;

        if (e.Key == Key.Escape && mods == ModifierKeys.None)
        {
            Done();
            return;
        }
        if (e.Key is Key.Back or Key.Delete && mods == ModifierKeys.None)
        {
            Captured?.Invoke(this, null);
            Done();
            return;
        }
        if (Shortcut.From(e) is not { } pressed)
        {
            // A modifier on its own: show what's held so far.
            Text = new Shortcut(Key.None, mods).ToString().Replace("None", "…");
            return;
        }
        Captured?.Invoke(this, pressed);
        Done();
    }

    /// <summary>Hands the focus back to the window, so the box shows its shortcut again.</summary>
    private void Done()
    {
        var scope = FocusManager.GetFocusScope(this);
        FocusManager.SetFocusedElement(scope, Window.GetWindow(this));
        Keyboard.Focus(Window.GetWindow(this));
        Show();
    }
}
