using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeanSQL.Services;

namespace LeanSQL.Views;

/// <summary>
/// A box that records a keyboard shortcut: click it, then push the keys. Backspace or Delete clears it.
/// Esc keeps the previous value. The box shows the shortcut, or "—" if there is no shortcut.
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

    /// <summary>
    /// The user pushed a shortcut (null: cleared). The owner decides if it keeps the shortcut, and calls
    /// <see cref="SetShortcut"/>.
    /// </summary>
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
        if (e.Key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift) return; // let Tab move between boxes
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
            // A modifier alone: show the keys that the user holds now.
            Text = new Shortcut(Key.None, mods).ToString().Replace("None", "…");
            return;
        }
        Captured?.Invoke(this, pressed);
        Done();
    }

    /// <summary>Gives the focus back to the window. Then the box shows its shortcut again.</summary>
    private void Done()
    {
        var scope = FocusManager.GetFocusScope(this);
        FocusManager.SetFocusedElement(scope, Window.GetWindow(this));
        Keyboard.Focus(Window.GetWindow(this));
        Show();
    }
}
