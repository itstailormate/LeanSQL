using System.Globalization;
using System.Windows.Input;

namespace LeanSQL.Services;

/// <summary>The commands of the app that have a keyboard shortcut. The user can change these shortcuts in Settings.</summary>
public enum AppCommand
{
    Execute, ExecuteBlock, ExecuteAnalyzer, ExecuteDetailed, EstimatedPlan, Cancel, ToggleResults, NewQuery, NewConnection, NewVisualQuery,
    OpenInVisualQuery, OpenFile, Save, SaveAs, CloseTab, History,
    CommentOut, RemoveComment, Beautify, Find, Replace, FindNext, FindPrevious, Autocomplete,
    CopyWithHeaders, OpenJson, Documentation
}

/// <summary>A key with its modifiers, for example Ctrl+Shift+F. The settings file keeps it as text.</summary>
public readonly record struct Shortcut(Key Key, ModifierKeys Modifiers)
{
    /// <summary>The shortcut of a key press. Returns null for a modifier key alone.</summary>
    public static Shortcut? From(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key
        };
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.None or Key.DeadCharProcessed)
            return null;
        return new Shortcut(key, Keyboard.Modifiers);
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    /// <summary>Reads "Ctrl+Shift+F", "F5", "Alt+Pause", "Ctrl+/". Returns null if the text is not a shortcut.</summary>
    public static Shortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split('+');
        // "Ctrl++" (the plus key): the last part is empty.
        if (parts.Length >= 2 && parts[^1].Length == 0) parts = parts[..^2].Append("+").ToArray();
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            switch (part.Trim().ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "win": modifiers |= ModifierKeys.Windows; break;
                default: return null;
            }
        }
        return KeyFromName(parts[^1].Trim()) is { } key ? new Shortcut(key, modifiers) : null;
    }

    private static readonly (Key Key, string Name)[] Names =
    {
        (Key.Cancel, "Break"), (Key.Pause, "Pause"), (Key.Return, "Enter"), (Key.Escape, "Esc"), (Key.Back, "Backspace"),
        (Key.Delete, "Del"), (Key.Insert, "Ins"), (Key.PageUp, "PgUp"), (Key.PageDown, "PgDn"), (Key.Space, "Space"),
        (Key.OemQuestion, "/"), (Key.OemPeriod, "."), (Key.OemComma, ","), (Key.OemMinus, "-"), (Key.OemPlus, "+"),
        (Key.OemSemicolon, ";"), (Key.OemQuotes, "'"), (Key.OemOpenBrackets, "["), (Key.OemCloseBrackets, "]"),
        (Key.OemPipe, "\\"), (Key.OemTilde, "`"), (Key.Multiply, "Num *"), (Key.Add, "Num +"), (Key.Subtract, "Num -"),
        (Key.Divide, "Num /")
    };

    private static string KeyName(Key key)
    {
        foreach (var (k, name) in Names)
            if (k == key) return name;
        if (key is >= Key.D0 and <= Key.D9) return ((int)(key - Key.D0)).ToString(CultureInfo.InvariantCulture);
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return "Num " + (int)(key - Key.NumPad0);
        return key.ToString();
    }

    private static Key? KeyFromName(string name)
    {
        foreach (var (k, n) in Names)
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return k;
        if (name.Length == 1 && char.IsDigit(name[0])) return Key.D0 + (name[0] - '0');
        if (name.StartsWith("Num ", StringComparison.OrdinalIgnoreCase) && name.Length == 5 && char.IsDigit(name[4]))
            return Key.NumPad0 + (name[4] - '0');
        return Enum.TryParse<Key>(name, ignoreCase: true, out var key) && key != Key.None ? key : null;
    }
}

/// <summary>A command as Settings shows it: where it operates, its name, and its built-in shortcuts.</summary>
public sealed record CommandInfo(AppCommand Command, string Group, string Name, IReadOnlyList<Shortcut> Defaults);

/// <summary>
/// The keyboard shortcuts of the commands of the app. These are the built-in shortcuts. For each command, the shortcuts set in
/// Settings replace them. Editing keys (Ctrl+C / V / X / Z / Y / A, Esc, Enter, Tab, arrows …) do not change. You cannot assign them.
/// </summary>
public static class KeyBindings
{
    /// <summary>A maximum of two shortcuts for each command.</summary>
    public const int Slots = 2;

    private static Shortcut S(Key key, ModifierKeys modifiers = ModifierKeys.None) => new(key, modifiers);
    private const ModifierKeys Ctrl = ModifierKeys.Control;
    private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;

    public static IReadOnlyList<CommandInfo> All { get; } = new CommandInfo[]
    {
        new(AppCommand.Execute, "Running", "Execute", new[] { S(Key.F5), S(Key.E, Ctrl) }),
        new(AppCommand.ExecuteBlock, "Running", "Execute only the open CTE or subselect", new[] { S(Key.F5, ModifierKeys.Shift) }),
        new(AppCommand.ExecuteAnalyzer, "Running", "Execute with Performance Analyzer", new[] { S(Key.F5, Ctrl) }),
        new(AppCommand.ExecuteDetailed, "Running", "Execute with Detailed Performance Analyzer", new[] { S(Key.F5, CtrlShift) }),
        new(AppCommand.EstimatedPlan, "Running", "Show estimated plan (doesn't run the query)", new[] { S(Key.L, Ctrl) }),
        new(AppCommand.Cancel, "Running", "Cancel the running query", new[] { S(Key.Pause, ModifierKeys.Alt), S(Key.Cancel, Ctrl) }),
        new(AppCommand.ToggleResults, "Running", "Show or hide the results", new[] { S(Key.R, Ctrl) }),
        new(AppCommand.NewQuery, "Tabs and files", "New query", new[] { S(Key.N, Ctrl) }),
        new(AppCommand.NewConnection, "Tabs and files", "New connection", new[] { S(Key.N, CtrlShift) }),
        new(AppCommand.NewVisualQuery, "Tabs and files", "New Visual Query", new[] { S(Key.Q, CtrlShift) }),
        new(AppCommand.OpenInVisualQuery, "Tabs and files", "Open the SELECT in Visual Query", new[] { S(Key.B, CtrlShift) }),
        new(AppCommand.OpenFile, "Tabs and files", "Open a file", new[] { S(Key.O, Ctrl) }),
        new(AppCommand.Save, "Tabs and files", "Save", new[] { S(Key.S, Ctrl) }),
        new(AppCommand.SaveAs, "Tabs and files", "Save as", new[] { S(Key.S, CtrlShift) }),
        new(AppCommand.CloseTab, "Tabs and files", "Close the tab", new[] { S(Key.W, Ctrl) }),
        new(AppCommand.History, "Tabs and files", "Open the history", new[] { S(Key.H, CtrlShift) }),
        new(AppCommand.CommentOut, "Editor", "Comment out", new[] { S(Key.K, Ctrl) }),
        new(AppCommand.RemoveComment, "Editor", "Remove comment", new[] { S(Key.K, CtrlShift) }),
        new(AppCommand.Beautify, "Editor", "Beautify", new[] { S(Key.F, CtrlShift) }),
        new(AppCommand.Find, "Editor", "Find", new[] { S(Key.F, Ctrl) }),
        new(AppCommand.Replace, "Editor", "Replace", new[] { S(Key.H, Ctrl) }),
        new(AppCommand.FindNext, "Editor", "Find next", new[] { S(Key.F3) }),
        new(AppCommand.FindPrevious, "Editor", "Find previous", new[] { S(Key.F3, ModifierKeys.Shift) }),
        new(AppCommand.Autocomplete, "Editor", "Open autocomplete", new[] { S(Key.Space, Ctrl) }),
        new(AppCommand.CopyWithHeaders, "Results", "Copy with headers", new[] { S(Key.C, CtrlShift) }),
        new(AppCommand.OpenJson, "Results", "Open the JSON viewer", new[] { S(Key.J, Ctrl) }),
        new(AppCommand.Documentation, "Help", "Open the documentation", new[] { S(Key.F1) })
    };

    private static Dictionary<AppCommand, IReadOnlyList<Shortcut>>? _loaded;
    private static Dictionary<AppCommand, IReadOnlyList<Shortcut>> Current => _loaded ??= Load(App.Settings.KeyBindings);

    /// <summary>The shortcuts changed in Settings. Menus and tooltips update their text.</summary>
    public static event EventHandler? Changed;

    public static CommandInfo Info(AppCommand command) => All.First(c => c.Command == command);

    public static IReadOnlyList<Shortcut> For(AppCommand command) => Current[command];

    /// <summary>True if a key press is one of the shortcuts of the command.</summary>
    public static bool Matches(AppCommand command, KeyEventArgs e) =>
        Shortcut.From(e) is { } pressed && Current[command].Contains(pressed);

    /// <summary>"F5" (the first shortcut), or "" if the command has no shortcut. Menus use this.</summary>
    public static string Text(AppCommand command) => Current[command] is [var first, ..] ? first.ToString() : "";

    /// <summary>A tooltip with the shortcuts of the command: "Execute (F5 / Ctrl+E)".</summary>
    public static string Tip(string text, AppCommand command) =>
        Current[command].Count == 0 ? text : $"{text} ({string.Join(" / ", Current[command])})";

    /// <summary>
    /// The reason why an app command cannot use a shortcut. Returns null if it can. Editing keys do not change.
    /// A shortcut without Ctrl or Alt must be a function key (or Pause / Break). Thus, normal keys still type text.
    /// </summary>
    public static string? WhyNot(Shortcut shortcut)
    {
        var (key, mods) = (shortcut.Key, shortcut.Modifiers);
        var ctrl = mods == ModifierKeys.Control;
        if (ctrl && key is Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.A or Key.Insert)
            return $"{shortcut} stays the editing shortcut it is everywhere in Windows.";
        if (mods == ModifierKeys.Shift && key is Key.Insert or Key.Delete)
            return $"{shortcut} stays the editing shortcut it is everywhere in Windows.";
        if (key is Key.Escape or Key.Return or Key.Tab or Key.Back or Key.Delete or Key.Left or Key.Right or Key.Up or Key.Down
            or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            return $"{KeyLabel(key)} keeps its usual job in lists and the editor.";
        if (mods is ModifierKeys.None or ModifierKeys.Shift && key is not (>= Key.F1 and <= Key.F24 or Key.Pause or Key.Cancel))
            return "Add Ctrl or Alt: without them the key would type instead.";
        if (mods == ModifierKeys.Alt && key is >= Key.A and <= Key.Z)
            return "Alt with a letter opens menus in Windows; add Ctrl or Shift.";
        return null;
    }

    /// <summary>Reads the shortcuts from the settings again, after different settings replaced them.</summary>
    public static void Reload()
    {
        _loaded = null;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static string KeyLabel(Key key) => new Shortcut(key, ModifierKeys.None).ToString();

    /// <summary>
    /// Saves the shortcuts set in Settings (only the shortcuts that are different from the built-in shortcuts) and
    /// applies them.
    /// </summary>
    public static void Apply(IReadOnlyDictionary<AppCommand, IReadOnlyList<Shortcut>> shortcuts)
    {
        var overrides = new Dictionary<string, List<string>>();
        foreach (var info in All)
        {
            var chosen = shortcuts.TryGetValue(info.Command, out var list) ? list : info.Defaults;
            if (!chosen.SequenceEqual(info.Defaults)) overrides[info.Command.ToString()] = chosen.Select(s => s.ToString()).ToList();
        }
        App.Settings.KeyBindings = overrides;
        App.Settings.Save();
        _loaded = Load(overrides);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// The built-in shortcuts, with the saved shortcuts on top of them. The method ignores entries that it cannot read
    /// and reserved entries.
    /// </summary>
    internal static Dictionary<AppCommand, IReadOnlyList<Shortcut>> Load(IReadOnlyDictionary<string, List<string>>? overrides)
    {
        var map = All.ToDictionary(c => c.Command, c => c.Defaults);
        if (overrides == null) return map;
        var changed = new HashSet<AppCommand>();
        foreach (var (name, texts) in overrides)
        {
            if (!Enum.TryParse<AppCommand>(name, out var command)) continue;
            map[command] = texts.Select(Shortcut.Parse).OfType<Shortcut>().Where(s => WhyNot(s) == null).Distinct().Take(Slots).ToList();
            changed.Add(command);
        }

        // A new version of LeanSQL can have a new command with a shortcut that the user already gave to a different command. The user wins.
        var taken = changed.SelectMany(c => map[c]).ToHashSet();
        foreach (var command in map.Keys.Except(changed).ToList()) map[command] = map[command].Where(s => !taken.Contains(s)).ToList();
        return map;
    }
}
