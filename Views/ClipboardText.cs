using System.Runtime.InteropServices;
using System.Windows;

namespace LeanSQL.Views;

/// <summary>Copies text to the clipboard of Windows.</summary>
internal static class ClipboardText
{
    /// <summary>Copies <paramref name="text"/>. Null: does nothing. If a different app holds the clipboard, the user can try again.</summary>
    public static void Copy(string? text)
    {
        if (text == null) return;
        try { Clipboard.SetText(text); }
        catch (COMException) { /* clipboard busy */ }
    }
}
