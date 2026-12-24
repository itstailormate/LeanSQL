using System.IO;
using System.Text.Json;

namespace LeanSQL.Services.Organizer;

/// <summary>
/// The folders of the Table Organizer, kept in %APPDATA%\LeanSQL\organizer.json (only names). Each edit saves immediately.
/// If the file is damaged, the app keeps it as organizer.json.bad. Thus, an empty start never overwrites the folders of
/// the user without a warning.
/// </summary>
public sealed class OrganizerStore
{
    private const string FileName = "organizer.json";

    private readonly OrganizerFile _file;
    private readonly Action<OrganizerFile> _save;
    private readonly Action _delete;

    public OrganizerStore() : this(() => LoadFrom(AppData.Folder), f => AppData.Save(FileName, f), DeleteFiles) { }

    /// <summary>For tests: the location of the file for reads, writes and the delete.</summary>
    public OrganizerStore(Func<OrganizerFile> load, Action<OrganizerFile> save, Action? delete = null)
    {
        _delete = delete ?? (() => { });
        try
        {
            _file = load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is locked (antivirus, OneDrive) or there is no access. Start empty, and never save this empty
            // state over the real file.
            _file = new OrganizerFile();
            LoadFailed = true;
        }
        _save = save;
    }

    /// <summary>
    /// The app could not read organizer.json. Edits operate for this session, but the app does not save them. Thus, the
    /// file stays safe.
    /// </summary>
    public bool LoadFailed { get; private set; }

    public IReadOnlyList<OrganizerFolder> Folders => _file.Folders;

    /// <summary>Occurs after each edit, when the edit is saved.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Reads organizer.json from <paramref name="folder"/>. If the file is not valid JSON, the method copies it to organizer.json.bad
    /// and returns an empty organizer. IO errors (and a failed .bad copy) throw exceptions. Thus, the store knows that it must not save.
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

    /// <summary>A file that a person edited can contain null lists or null entries. The tree must never see them.</summary>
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

    /// <summary>Deletes all folders and the file. If the app cannot delete the file, the method throws an exception and changes nothing.</summary>
    public void Clear()
    {
        _delete();
        _file.Folders.Clear();
        LoadFailed = false; // there is no file to keep safe now
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void DeleteFiles()
    {
        AppData.Delete(FileName);
        AppData.Delete(FileName + ".bad");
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

    /// <param name="hex">"#RRGGBB" ("#" is optional), or null for the default colour.</param>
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
    /// Moves a folder into a different folder (null = top level), at <paramref name="index"/> among its new siblings, as they show
    /// before the move (-1 = last). The method refuses the move if the target is the folder itself or in it, or if nothing changes.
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
    /// Tables (or columns) from the Servers view, into one folder. The method merges each one with the same table
    /// if it is already in the folder. This is one edit, saved one time. Returns the item in the folder for each one,
    /// in the given sequence.
    /// </summary>
    public IReadOnlyList<OrganizerTable> AddTables(OrganizerFolder folder, IReadOnlyList<DroppedTable> tables)
    {
        var items = tables.Select(t => OrganizerRules.AddOrMerge(folder, t.Table, t.Column)).ToList();
        if (items.Count > 0) Commit();
        return items;
    }

    /// <summary>
    /// Moves more than one table (each with its folder) to one position in <paramref name="to"/>, in the given sequence, saved one time.
    /// <paramref name="index"/> is the position as shown before the move (-1 = last). If a table is already in
    /// <paramref name="to"/> (as a different item for the same table), the method merges it into that item.
    /// </summary>
    public void MoveTables(IReadOnlyList<TableInFolder> tables, OrganizerFolder to, int index = -1)
    {
        var moving = tables.Select(t => t.Table).ToHashSet();
        // The moved tables go in front of this item. It does not move while the other items move. If there is no item,
        // the tables go to the end.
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

    /// <summary>
    /// Removes an item from one list and puts it at a position in a different list (or the same list). Returns false if
    /// nothing changes.
    /// </summary>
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

    /// <summary>Removes more than one table at a time (each with its folder). Saved one time.</summary>
    public void RemoveTables(IReadOnlyList<TableInFolder> tables)
    {
        var changed = false;
        foreach (var (table, folder) in tables) changed |= folder.Tables.Remove(table);
        if (changed) Commit();
    }

    /// <summary>The parent folder of a folder. Null at the top level.</summary>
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
