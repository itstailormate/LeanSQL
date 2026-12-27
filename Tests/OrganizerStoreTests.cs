using System.IO;
using System.Text.Json;
using LeanSQL.Services;
using LeanSQL.Services.Organizer;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Counts the saves, and writes nothing.</summary>
internal sealed class CountedOrganizerFile(OrganizerFile content, Action saved) : JsonFile<OrganizerFile>("not used")
{
    public override (OrganizerFile Value, bool Damaged) Load() => (content, false);
    public override void Save(OrganizerFile value) => saved();
}

/// <summary>Table Organizer storage: edits save immediately, a folder move cannot lose a subtree, and damaged files are kept.</summary>
public class OrganizerStoreTests
{
    private int _saves;
    private OrganizerStore NewStore(OrganizerFile? content = null) => new(new CountedOrganizerFile(content ?? new OrganizerFile(), () => _saves++));

    private static OrganizerTable T(string table, params string[] columns) =>
        new() { Server = "sqlserver01", Database = "SalesDb", Schema = "dbo", Table = table, Columns = columns.ToList() };

    private static OrganizerTable Add(OrganizerStore store, OrganizerFolder folder, OrganizerTable table, string? column = null) =>
        store.AddTables(folder, new[] { new DroppedTable(table, column) })[0];

    [Fact]
    public void AddFolder_Nested_SavesEachTime()
    {
        var store = NewStore();
        var shop = store.AddFolder(null, "Shop orders");
        store.AddFolder(shop, "Billing");
        Assert.Single(store.Folders);
        Assert.Single(store.Folders[0].Folders);
        Assert.Equal(2, _saves);
    }

    [Fact]
    public void MoveFolder_IntoOwnChild_Refused()
    {
        var store = NewStore();
        var shop = store.AddFolder(null, "Shop orders");
        var billing = store.AddFolder(shop, "Billing");
        _saves = 0;
        Assert.False(store.MoveFolder(shop, billing));
        Assert.False(store.MoveFolder(shop, shop));
        Assert.Same(shop, store.Folders.Single());
        Assert.Same(billing, shop.Folders.Single());
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void MoveFolder_ToRoot()
    {
        var store = NewStore();
        var shop = store.AddFolder(null, "Shop orders");
        var billing = store.AddFolder(shop, "Billing");
        Assert.True(store.MoveFolder(billing, null));
        Assert.Equal(2, store.Folders.Count);
        Assert.Empty(shop.Folders);
        Assert.Null(store.ParentOf(billing));
    }

    [Fact]
    public void MoveTable_IntoFolderWithSameTable_Merges()
    {
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        var b = store.AddFolder(null, "B");
        var inA = Add(store, a, T("Result"), "ResultId");
        Add(store, b, T("Result"), "Value");
        store.MoveTables(new[] { new TableInFolder(inA, a) }, b);
        Assert.Empty(a.Tables);
        Assert.Equal(new[] { "Value", "ResultId" }, b.Tables.Single().Columns);
    }

    [Fact]
    public void SetColor_BadHex_Throws_GoodHex_Normalised()
    {
        var store = NewStore();
        var shop = store.AddFolder(null, "Shop orders");
        Assert.Throws<ArgumentException>(() => store.SetColor(shop, "#abc"));
        store.SetColor(shop, "1d9e75");
        Assert.Equal("#1D9E75", shop.Color);
        store.SetColor(shop, null);
        Assert.Null(shop.Color);
    }

    [Fact]
    public void Rename_EmptyIsIgnored()
    {
        var store = NewStore();
        var shop = store.AddFolder(null, "Shop orders");
        store.Rename(shop, "   ");
        Assert.Equal("Shop orders", shop.Name);
        store.Rename(shop, "  Shop  ");
        Assert.Equal("Shop", shop.Name);
    }

    [Fact]
    public void Json_HoldsOnlyNames()
    {
        var file = new OrganizerFile
        {
            Folders = { new OrganizerFolder { Name = "Shop", Color = "#378ADD", Tables = { T("Result", "Value") } } }
        };
        var names = new HashSet<string>();
        void Collect(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var p in e.EnumerateObject()) { names.Add(p.Name); Collect(p.Value); }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var i in e.EnumerateArray()) Collect(i);
        }
        Collect(JsonDocument.Parse(JsonSerializer.Serialize(file)).RootElement);
        Assert.Equal(
            new[] { "Color", "Columns", "Database", "Folders", "Id", "Name", "Schema", "Server", "Table", "Tables" },
            names.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void DamagedFile_KeptAsBad_AndStartsEmpty()
    {
        var folder = Path.Combine(Path.GetTempPath(), "LeanSQL-organizer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "organizer.json"), "{ not json");
            Assert.Empty(new OrganizerStore(folder).Folders);
            Assert.Equal("{ not json", File.ReadAllText(Path.Combine(folder, "organizer.json.bad")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void MissingFile_StartsEmpty_NoBadFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "LeanSQL-organizer-" + Guid.NewGuid().ToString("N"));
        Assert.Empty(new OrganizerStore(folder).Folders);
        Assert.False(File.Exists(Path.Combine(folder, "organizer.json.bad")));
    }

    [Fact]
    public void UnreadableFile_NothingIsSavedOverIt()
    {
        // The app must never replace a locked organizer.json, or one that it cannot read, with the empty organizer that it shows.
        var folder = Path.Combine(Path.GetTempPath(), "LeanSQL-organizer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "organizer.json");
            new OrganizerStore(folder).AddFolder(null, "Mine");
            var before = File.ReadAllText(path);
            OrganizerStore store;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) store = new OrganizerStore(folder);
            Assert.True(store.LoadFailed);
            store.AddFolder(null, "Shop orders");
            Assert.Single(store.Folders);
            Assert.Equal(before, File.ReadAllText(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void NullListsInTheFile_BecomeEmpty()
    {
        var folder = Path.Combine(Path.GetTempPath(), "LeanSQL-organizer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "organizer.json"),
                "{\"Folders\":[{\"Name\":\"A\",\"Folders\":null,\"Tables\":[{\"Table\":\"T\",\"Columns\":null}]},null]}");
            var a = Assert.Single(new OrganizerStore(folder).Folders);
            Assert.Empty(a.Folders);
            Assert.Empty(Assert.Single(a.Tables).Columns);

            File.WriteAllText(Path.Combine(folder, "organizer.json"), "{\"Folders\":null}");
            Assert.Empty(new OrganizerStore(folder).Folders);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static string Names(IEnumerable<OrganizerFolder> folders) => string.Join(",", folders.Select(f => f.Name));
    private static string Names(IEnumerable<OrganizerTable> tables) => string.Join(",", tables.Select(t => t.Table));

    [Fact]
    public void MoveFolder_Reorders_AmongSiblings()
    {
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        store.AddFolder(null, "B");
        var c = store.AddFolder(null, "C");
        Assert.True(store.MoveFolder(c, null, 0));      // above A
        Assert.Equal("C,A,B", Names(store.Folders));
        Assert.True(store.MoveFolder(c, null, 3));      // below B (the index as shown before the move)
        Assert.Equal("A,B,C", Names(store.Folders));
        _saves = 0;
        Assert.False(store.MoveFolder(a, null, 1));     // immediately above B: its current position
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void MoveFolder_ToAPlaceUnderAnotherFolder()
    {
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        store.AddFolder(a, "X");
        var b = store.AddFolder(null, "B");
        Assert.True(store.MoveFolder(b, a, 0));
        Assert.Equal("B,X", Names(a.Folders));
        Assert.Equal("A", Names(store.Folders));
    }

    [Fact]
    public void MoveTable_Reorders_InTheSameFolder()
    {
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        Add(store, a, T("T1"));
        Add(store, a, T("T2"));
        var t3 = Add(store, a, T("T3"));
        store.MoveTables(new[] { new TableInFolder(t3, a) }, a, 0);
        Assert.Equal("T3,T1,T2", Names(a.Tables));
        store.MoveTables(new[] { new TableInFolder(t3, a) }, a, 3);
        Assert.Equal("T1,T2,T3", Names(a.Tables));
    }

    [Fact]
    public void MoveTable_ToAPlaceInAnotherFolder()
    {
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        var b = store.AddFolder(null, "B");
        var t = Add(store, a, T("T"));
        Add(store, b, T("U1"));
        Add(store, b, T("U2"));
        store.MoveTables(new[] { new TableInFolder(t, a) }, b, 1);
        Assert.Equal("U1,T,U2", Names(b.Tables));
        Assert.Empty(a.Tables);
    }

    [Fact]
    public void MoveTables_KeepTheirOrder_AndSaveOnce()
    {
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        var b = store.AddFolder(null, "B");
        var t1 = Add(store, a, T("T1"));
        Add(store, a, T("T2"));
        var t3 = Add(store, a, T("T3"));
        Add(store, b, T("U"));
        _saves = 0;
        store.MoveTables(new[] { new TableInFolder(t1, a), new TableInFolder(t3, a) }, b, 0);
        Assert.Equal("T1,T3,U", Names(b.Tables));
        Assert.Equal("T2", Names(a.Tables));
        Assert.Equal(1, _saves);
    }

    [Fact]
    public void RemoveTables_SavesOnce()
    {
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        var t1 = Add(store, a, T("T1"));
        var t2 = Add(store, a, T("T2"));
        _saves = 0;
        store.RemoveTables(new[] { new TableInFolder(t1, a), new TableInFolder(t2, a) });
        Assert.Empty(a.Tables);
        Assert.Equal(1, _saves);
    }

    [Fact]
    public void AddTables_SavesOnce_AndMergesTheSameTable()
    {
        // "Add 12 tables to Table Organizer" is one edit: one save, one rebuild, one state check.
        var store = NewStore();
        var a = store.AddFolder(null, "A");
        _saves = 0;
        var added = store.AddTables(a, new[]
        {
            new DroppedTable(T("Result"), "ResultId"), new DroppedTable(T("Parcel"), null), new DroppedTable(T("result"), "Value")
        });
        Assert.Equal(1, _saves);
        Assert.Equal(new[] { "Result", "Parcel" }, a.Tables.Select(t => t.Table));
        Assert.Equal(new[] { "ResultId", "Value" }, a.Tables[0].Columns);
        Assert.Same(a.Tables[0], added[2]);
    }
}
