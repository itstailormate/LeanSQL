using System.Runtime.InteropServices;
using System.Windows;

namespace LeanSQL.Views;

internal static class ClipboardText
{
    /// <summary>
    /// Copies <paramref name="text"/>. Null: does nothing. If a different app holds the clipboard, a message tells it. If not, the user
    /// pastes the previous data and does not see it.
    /// </summary>
    public static void Copy(string? text)
    {
        if (text == null) return;
        try { Clipboard.SetText(text); }
        catch (COMException)
        {
            // Windows can fail after it took the text. Thus, the message does not say that nothing was copied.
            ThemedDialog.Notify(Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive), DialogKind.Warning,
                "The copy may have failed", "Another program is using the clipboard. Copy again before you paste.");
        }
    }
}
