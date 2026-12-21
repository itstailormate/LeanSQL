using System.IO;
using System.Text.Json;

namespace LeanSQL.Services.Organizer;

/// <summary>
/// The Table Organizer's folders, kept in %APPDATA%\LeanSQL\organizer.json (names only). Every edit saves at once.
/// A damaged file is kept as organizer.json.bad, so starting empty never overwrites the user's folders unseen.
/// </summary>
public sealed class OrganizerStore
{
    private const string FileName = "organizer.json";

    private readonly OrganizerFile _file;
    private readonly Action<OrganizerFile> _save;

    public OrganizerStore() : this(() => LoadFrom(AppData.Folder), f => AppData.Save(FileName, f)) { }

    /// <summary>For tests: where the file comes from and goes to.</summary>
    public OrganizerStore(Func<OrganizerFile> load, Action<OrganizerFile> save)
    {
        try
        {
            _file = load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Locked (antivirus, OneDrive) or no access: start empty, and never save that over the real file.
            _file = new OrganizerFile();
            LoadFailed = true;
        }
        _save = save;
    }

    /// <summary>organizer.json couldn't be read: edits work for this session but aren't saved, so the file survives.</summary>
    public bool LoadFailed { get; }

    public IReadOnlyList<OrganizerFolder> Folders => _file.Folders;

    /// <summary>Raised after every edit, once it has been saved.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Reads organizer.json from <paramref name="folder"/>. A file that isn't valid JSON is copied to organizer.json.bad
    /// and an empty organizer returned. IO errors (and a failed .bad copy) are thrown, so the store knows not to save.
    /// </summary>
    internal static OrganizerFile LoadFrom(string folder)
    {
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return new OrganizerFile();
        var text = File.ReadAllText(path);
        try
        {
            return Normalize(JsonSerializer.Deserialize<OrganizerFile>(text));
        }
        catch (JsonException)
        {
            File.Copy(path, path + ".bad", overwrite: true);
            return new OrganizerFile();
        }
    }

    /// <summary>A hand-edited file can hold null lists or entries; the tree must never see them.</summary>
    private static OrganizerFile Normalize(OrganizerFile? file)
    {
        file ??= new OrganizerFile();
        file.Folders = Clean(file.Folders);
        return file;

        static List<OrganizerFolder> Clean(List<OrganizerFolder>? folders)
        {
            var list = folders?.Where(f => f != null).ToList() ?? new List<OrganizerFolder>();
            foreach (var f in list)
            {
                f.Name ??= "";
                f.Folders = Clean(f.Folders);
                f.Tables = f.Tables?.Where(t => t != null).ToList() ?? new List<OrganizerTable>();
                foreach (var t in f.Tables)
                {
                    t.Server ??= ""; t.Database ??= ""; t.Schema ??= ""; t.Table ??= "";
                    t.Columns = t.Columns?.Where(c => c != null).ToList() ?? new List<string>();
                }
            }
            return list;
        }
    }

    public OrganizerFolder AddFolder(OrganizerFolder? parent, string name)
    {
        var folder = new OrganizerFolder { Name = name.Trim() };
        ListFor(parent).Add(folder);
        Commit();
        return folder;
    }

    public void Rename(OrganizerFolder folder, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == folder.Name) return;
        folder.Name = name;
        Commit();
    }

    /// <param name="hex">"#RRGGBB" ("#" optional) or null for the default colour.</param>
    public void SetColor(OrganizerFolder folder, string? hex)
    {
        string? color = null;
        if (hex != null)
        {
            if (!OrganizerColors.TryParseHex(hex, out var parsed))
                throw new ArgumentException("Not a #RRGGBB colour.", nameof(hex));
            color = parsed;
        }
        folder.Color = color;
        Commit();
    }

    public void Remove(OrganizerFolder folder)
    {
        ListFor(ParentOf(folder)).Remove(folder);
        Commit();
    }

    /// <summary>
    /// Moves a folder under another (null = top level), at <paramref name="index"/> among its new siblings as they are
    /// shown before the move (-1 = last). Refused when the target is the folder itself or inside it, or nothing changes.
    /// </summary>
    public bool MoveFolder(OrganizerFolder folder, OrganizerFolder? newParent, int index = -1)
    {
        if (newParent != null && OrganizerRules.IsInside(newParent, folder)) return false;
        var from = ListFor(ParentOf(folder));
        var to = ListFor(newParent);
        if (!Place(from, to, folder, index)) return false;
        Commit();
        return true;
    }

    /// <summary>
    /// Tables (or columns) brought in from the Servers view, into one folder: each is merged with the same table
    /// already there. One edit, saved once. Returns the folder's item for each, in the order given.
    /// </summary>
    public IReadOnlyList<OrganizerTable> AddTables(OrganizerFolder folder, IReadOnlyList<DroppedTable> tables)
    {
        var items = tables.Select(t => OrganizerRules.AddOrMerge(folder, t.Table, t.Column)).ToList();
        if (items.Count > 0) Commit();
        return items;
    }

    /// <summary>
    /// Several tables (each with its folder) to one place in <paramref name="to"/>, in the order given, saved once.
    /// <paramref name="index"/> is the place as shown before the move (-1 = last); a table that's already in
    /// <paramref name="to"/> (another item for the same table) is merged into that item instead.
    /// </summary>
    public void MoveTables(IReadOnlyList<TableInFolder> tables, OrganizerFolder to, int index = -1)
    {
        var moving = tables.Select(t => t.Table).ToHashSet();
        // The item the moved tables go in front of; it stays put while the others move. None: the end.
        var anchor = index < 0 ? null : to.Tables.Skip(index).FirstOrDefault(t => !moving.Contains(t));
        var insert = new List<OrganizerTable>();
        var changed = false;
        foreach (var (table, from) in tables)
        {
            if (!from.Tables.Remove(table)) continue;
            changed = true;
            if (to.Tables.Any(t => !moving.Contains(t) && OrganizerRules.SameTable(t, table)))
                OrganizerRules.AddOrMerge(to, table, null);
            else
                insert.Add(table);
        }
        to.Tables.InsertRange(anchor == null ? to.Tables.Count : to.Tables.IndexOf(anchor), insert);
        if (changed) Commit();
    }

    /// <summary>Takes an item out of one list and puts it at a place in another (or the same) list. False when nothing changes.</summary>
    private static bool Place<T>(List<T> from, List<T> to, T item, int index)
    {
        var old = from.IndexOf(item);
        if (old < 0) return false;
        if (index < 0 || index > to.Count) index = to.Count;
        if (ReferenceEquals(from, to))
        {
            if (index > old) index--;
            if (index == old) return false;
        }
        from.RemoveAt(old);
        to.Insert(index, item);
        return true;
    }

    /// <summary>Several tables at once (each with its folder); saved once.</summary>
    public void RemoveTables(IReadOnlyList<TableInFolder> tables)
    {
        var changed = false;
        foreach (var (table, folder) in tables) changed |= folder.Tables.Remove(table);
        if (changed) Commit();
    }

    /// <summary>The folder a folder is in; null at the top level.</summary>
    public OrganizerFolder? ParentOf(OrganizerFolder folder) => FindParent(_file.Folders, null, folder);

    private static OrganizerFolder? FindParent(List<OrganizerFolder> list, OrganizerFolder? owner, OrganizerFolder target)
    {
        foreach (var f in list)
        {
            if (ReferenceEquals(f, target)) return owner;
            if (FindParent(f.Folders, f, target) is { } found) return found;
        }
        return null;
    }

    private List<OrganizerFolder> ListFor(OrganizerFolder? parent) => parent?.Folders ?? _file.Folders;

    private void Commit()
    {
        if (!LoadFailed) _save(_file);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
