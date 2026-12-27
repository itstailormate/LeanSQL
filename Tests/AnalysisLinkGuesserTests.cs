using LeanSQL.Services.Analysis;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The links that the schema map guesses from column names (§9 of the design).</summary>
public class AnalysisLinkGuesserTests
{
    private sealed class Db
    {
        private readonly List<AnalysedTable> _tables = new();
        private readonly List<AnalysedIndex> _indexes = new();
        private readonly List<AnalysedForeignKey> _fks = new();

        /// <summary>A table whose first column is its primary key (or a composite key, if <paramref name="keyColumns"/> > 1).</summary>
        public Db Table(string schema, string name, string columns, int keyColumns = 1)
        {
            var id = _tables.Count + 1;
            var cols = columns.Split(' ').Select((c, i) =>
            {
                var parts = c.Split(':');
                return new AnalysedColumn(i + 1, parts[0], parts.Length > 1 ? parts[1] : "int", 4, false, i < keyColumns);
            }).ToList();
            _tables.Add(new AnalysedTable(id, schema, name, name.Contains('_') ? name[..name.IndexOf('_')] : name, 0, 0, 0, cols));
            if (keyColumns > 0) _indexes.Add(new AnalysedIndex(id, "PK_" + name, Enumerable.Range(1, keyColumns).ToList(), true, true, false));
            return this;
        }

        public Db Index(string table, string column)
        {
            var t = _tables.First(x => x.Name == table);
            _indexes.Add(new AnalysedIndex(t.ObjectId, "IX_" + column, [t.Columns.First(c => c.Name == column).Ordinal], false, false, false));
            return this;
        }

        public Db Fk(string child, string column, string parent, string? parentColumn = null)
        {
            var c = _tables.First(x => x.Name == child);
            var p = _tables.First(x => x.Name == parent);
            var parentOrdinal = parentColumn == null ? 1 : p.Columns.First(x => x.Name == parentColumn).Ordinal;
            _fks.Add(new AnalysedForeignKey("FK", c.ObjectId, p.ObjectId, [(c.Columns.First(x => x.Name == column).Ordinal, parentOrdinal)],
                false, false, false, false));
            return this;
        }

        public DatabasePicture Picture => new("srv", "db", _tables, _fks, _indexes);
    }

    private static List<(string Link, int Score)> Guess(Db db, bool samePrefixOnly = false)
    {
        var p = db.Picture;
        return LinkGuesser.Guess(p, samePrefixOnly).Select(g =>
            ($"{p.Table(g.ChildId)!.Name}.{p.Table(g.ChildId)!.Column(g.ChildColumn)!.Name}>{p.Table(g.ParentId)!.Name}." +
             p.Table(g.ParentId)!.Column(g.ParentColumn)!.Name, g.Score)).OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void Guess_ExactKeyName_95()
    {
        var db = new Db().Table("dbo", "Customer", "CustomerId Name:nvarchar").Table("shop", "Parcel", "ParcelId CustomerId");
        Assert.Equal(new[] { ("Parcel.CustomerId>Customer.CustomerId", 95) }, Guess(db));
    }

    [Fact]
    public void Guess_SameSchemaAndIndexed_Capped100()
    {
        var db = new Db().Table("dbo", "Customer", "CustomerId").Table("dbo", "Parcel", "ParcelId CustomerId").Index("Parcel", "CustomerId");
        Assert.Equal(new[] { ("Parcel.CustomerId>Customer.CustomerId", 100) }, Guess(db));
    }

    [Fact]
    public void Guess_TableNamePlusId_ForBareIdKey_90()
    {
        var db = new Db().Table("dbo", "Order", "ID").Table("x", "Line", "LineId OrderID Order_ID");
        Assert.Equal(new[] { ("Line.OrderID>Order.ID", 90), ("Line.Order_ID>Order.ID", 90) }, Guess(db));
    }

    [Fact]
    public void Guess_Plural_Minus5()
    {
        var db = new Db().Table("dbo", "Orders", "ID").Table("x", "Line", "LineId OrderID");
        Assert.Equal(new[] { ("Line.OrderID>Orders.ID", 85) }, Guess(db));
    }

    [Fact]
    public void Guess_PluralIes_Minus5()
    {
        var db = new Db().Table("dbo", "Categories", "ID").Table("x", "Product", "ProductId CategoryId");
        Assert.Equal(new[] { ("Product.CategoryId>Categories.ID", 85) }, Guess(db));
    }

    [Fact]
    public void Guess_WithoutPrefix_Minus10()
    {
        var db = new Db().Table("dbo", "ERP_Orders", "ID").Table("x", "Line", "LineId OrderID");
        Assert.Equal(new[] { ("Line.OrderID>ERP_Orders.ID", 75) }, Guess(db));
    }

    [Fact]
    public void Guess_Ambiguous_Minus25_UsuallyHidden()
    {
        var db = new Db().Table("a", "Order", "ID").Table("b", "Order", "ID").Table("c", "Line", "LineId OrderID");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_TypeMismatch_Never()
    {
        var db = new Db().Table("dbo", "Customer", "CustomerId").Table("shop", "Parcel", "ParcelId CustomerId:bigint");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_ColumnWithRealFk_Never()
    {
        var db = new Db().Table("dbo", "Customer", "CustomerId").Table("dbo", "Other", "OtherId")
            .Table("shop", "Parcel", "ParcelId CustomerId").Fk("Parcel", "CustomerId", "Other");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_OwnTablesKey_Never()
    {
        var db = new Db().Table("dbo", "Order", "ID OrderID");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_GenericNames_Never()
    {
        var db = new Db().Table("dbo", "Country", "Code:char").Table("x", "Address", "AddressId Code:char");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_CompositeKeyParent_NotATarget()
    {
        var db = new Db().Table("dbo", "Customer", "CustomerId Site", keyColumns: 2).Table("shop", "Parcel", "ParcelId CustomerId");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_CaseInsensitive()
    {
        var db = new Db().Table("dbo", "Customer", "CustomerId").Table("shop", "Parcel", "ParcelId CUSTOMERID");
        Assert.Equal(new[] { ("Parcel.CUSTOMERID>Customer.CustomerId", 95) }, Guess(db));
    }

    [Fact]
    public void Guess_Reason_NamesTheRule()
    {
        var db = new Db().Table("dbo", "ERP_Orders", "ID").Table("x", "Line", "LineId OrderID");
        var g = Assert.Single(LinkGuesser.Guess(db.Picture));
        Assert.Contains("plural", g.Reason);
        Assert.Contains("prefix", g.Reason);
    }

    [Fact]
    public void Guess_OwnPrimaryKey_NeverPointsAnywhere()
    {
        // Customer and CustomerDetail share the key name. No key is a pointer. Thus, there are no 100% guesses in the two directions.
        var db = new Db().Table("dbo", "Customer", "CustomerId").Table("dbo", "CustomerDetail", "CustomerId Notes:nvarchar");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_ReverseOfARealForeignKey_Never()
    {
        // A real FK goes from Customer.CustomerCode to Account.CustomerCode (a unique column). A guess in the opposite direction
        // (Account.CustomerCode → the key of Customer with the same name, score 100) is in conflict with it.
        var db = new Db().Table("dbo", "Customer", "CustomerCode:char").Table("dbo", "Account", "AccountId CustomerCode:char")
            .Fk("Customer", "CustomerCode", "Account", "CustomerCode");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_HistoryKey_DateColumnsDontCount()
    {
        // sales tables with the key (EndDate, MEMBERID): the key is MEMBERID.
        var db = new Db().Table("sales", "WEB_MEMBERS", "EndDate:datetime2 MEMBERID", keyColumns: 2)
            .Table("sales", "WEB_VISITS", "EndDate:datetime2 ID MEMBERID", keyColumns: 2);
        Assert.Equal(new[] { ("WEB_VISITS.MEMBERID>WEB_MEMBERS.MEMBERID", 100) }, Guess(db));
    }

    [Fact]
    public void Guess_HistoryKey_BareId_TableNameWithoutPrefix()
    {
        // (EndDate, ID) on WEB_ORDERS: ORDERID → ORDERS (no prefix −10, singular −5) = 75, same schema +5 = 80.
        var db = new Db().Table("sales", "WEB_ORDERS", "EndDate:datetime2 ID", keyColumns: 2)
            .Table("sales", "WEB_ORDERLINE", "EndDate:datetime2 ID ORDERID", keyColumns: 2);
        Assert.Equal(new[] { ("WEB_ORDERLINE.ORDERID>WEB_ORDERS.ID", 80) }, Guess(db));
    }

    [Fact]
    public void Guess_KeyOfDatesOnly_IsNoKey()
    {
        var db = new Db().Table("dbo", "Calendar", "CalendarDate:date").Table("dbo", "Sales", "SalesId CalendarDate:date");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_TwoNonDateKeyColumns_StillNotATarget()
    {
        var db = new Db().Table("dbo", "Customer", "CustomerId Site EndDate:datetime2", keyColumns: 3).Table("shop", "Parcel", "ParcelId CustomerId");
        Assert.Empty(Guess(db));
    }

    [Fact]
    public void Guess_SamePrefixOnly_SkipsOtherPrefixes()
    {
        var db = new Db().Table("sales", "WEB_ORDERS", "EndDate:datetime2 ID", keyColumns: 2)
            .Table("sales", "WEB_ORDERLINE", "EndDate:datetime2 ID ORDERID", keyColumns: 2)
            .Table("sales", "APP_ORDER_REF", "EndDate:datetime2 ID ORDERID", keyColumns: 2);
        Assert.Equal(2, Guess(db).Count);
        Assert.Equal(new[] { ("WEB_ORDERLINE.ORDERID>WEB_ORDERS.ID", 80) }, Guess(db, samePrefixOnly: true));
    }

    [Fact]
    public void Guess_SamePrefixOnly_AmbiguityCountsOnlyThatPrefix()
    {
        // Two Order tables, with two prefixes. Usually the link is ambiguous (−25, hidden). With "same prefix only", there is one match:
        // table name + Id 90, without the app prefix −10, same schema +5 = 85.
        var db = new Db().Table("dbo", "ERP_Order", "ID").Table("dbo", "WEB_Order", "ID").Table("dbo", "ERP_Line", "LineId OrderID");
        Assert.Empty(Guess(db));
        Assert.Equal(new[] { ("ERP_Line.OrderID>ERP_Order.ID", 85) }, Guess(db, samePrefixOnly: true));
    }
}
