using LeanSQL.Builder.JsonWriter;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The fields of an object that the JSON_VALUE writer finds in the rows of a result, and its texts.</summary>
public class ExtractQueryTests
{
    private const string Payment = """
        {"payment":{"date":"2026-12-20T10:33:17.5310633Z","price":89900.0,"method":"bankTransfer","cards":null,"methods":[1]}}
        """;

    private static ExtractQuery Query(string[] members, KeyPick? pick, params string?[] rows) =>
        ExtractQuery.Create(SourceQuery.For("SELECT Id, Payload FROM dbo.Requests", 0, new[] { "Id", "Payload" }), 1,
            ObjectKeys.Read(rows, members), members, pick ?? KeyPick.Below());

    private static ExtractQuery OfPayment(KeyPick? pick, params string?[] rows) => Query(new[] { "payment" }, pick, rows);


    private static string[] Taken(ExtractQuery q) => q.Fields.Where(f => f.Take).Select(f => f.Path).ToArray();

    [Fact]
    public void Types_of_the_fields() =>
        Assert.Equal(new[] { "datetimeoffset", "decimal(18,2)", "nvarchar(4000)", "nvarchar(4000)", TypeGuess.Json },
            OfPayment(null, Payment).Fields.Select(f => f.Type));

    [Fact]
    public void All_fields_are_ticked_but_lists()
    {
        var q = OfPayment(null, Payment);
        Assert.Equal(new[] { "$.date", "$.price", "$.method", "$.cards" }, Taken(q));
        Assert.Equal(new[] { true, false }, q.Kept.Select(k => k.Keep));
    }

    [Fact]
    public void Pick_ticks_one_field() => Assert.Equal(new[] { "$.price" }, Taken(OfPayment(KeyPick.Below("price"), Payment)));

    [Fact]
    public void Nested_objects_unpack()
    {
        var field = Assert.Single(OfPayment(null, """{"payment":{"customer":{"name":"x"}}}""").Fields);
        Assert.Equal(("$.customer.name", "CustomerName"), (field.Path, field.Name));
        Assert.Equal("$.payment.customer.name", field.FullPath);
    }

    [Fact]
    public void Share_counts_every_row()
    {
        var price = OfPayment(null, Payment, null, "{}", """{"payment":[{"price":1}]}""", """{"payment":5}""").Fields.Single(f => f.Path == "$.price");
        Assert.Equal((1, 5), (price.Found, price.Items));
    }

    [Fact]
    public void Clicked_null_that_is_an_object_elsewhere() =>
        Assert.Equal(new[] { "$.cards.code" }, Taken(OfPayment(KeyPick.Below("cards"), Payment, """{"payment":{"cards":{"code":"x"}}}""")));

    [Fact]
    public void Clicked_null_that_is_a_list_elsewhere()
    {
        var q = OfPayment(KeyPick.Below("cards"), Payment, """{"payment":{"cards":[1]}}""");
        Assert.Equal(new[] { "$.cards" }, Taken(q));
        Assert.Equal(TypeGuess.Json, q.Fields.Single(f => f.Take).Type);
    }

    [Fact]
    public void Text_over_4000_characters_starts_unticked()
    {
        static string Note(int length) => """{"payment":{"note":"@"}}""".Replace("@", new string('x', length));
        const string note = "note is longer than 4,000 characters in some rows. JSON_VALUE returns NULL for those values.";

        Assert.Empty(Taken(OfPayment(null, Note(4001))));
        Assert.Empty(Taken(OfPayment(KeyPick.Below("note"), Note(4001))));
        Assert.Contains(note, OfPayment(null, Note(4001)).Notes);

        Assert.Equal(new[] { "$.note" }, Taken(OfPayment(null, Note(4000))));
        Assert.DoesNotContain(note, OfPayment(null, Note(4000)).Notes);
    }

    [Fact]
    public void A_field_that_is_text_and_a_list_starts_ticked_with_a_note()
    {
        string[] rows = { """{"payment":{"note":"abc"}}""", """{"payment":{"note":[]}}""", """{"payment":{"note":"def"}}""" };
        var q = OfPayment(null, rows);
        Assert.Equal(new[] { "$.note" }, Taken(q));
        Assert.True(Assert.Single(q.Fields).IsMixed);
        Assert.Contains("note is a list or an object in some rows, and a plain value in others. The column returns both, as text.", q.Notes);
        Assert.DoesNotContain(OfPayment(null, Payment).Notes, n => n.Contains("in others"));

        // Also if the user clicked the object around it, in a row where that object is null.
        var clicked = OfPayment(KeyPick.Below("c"), """{"payment":{"c":null}}""", """{"payment":{"c":{"n":"x"}}}""", """{"payment":{"c":{"n":[1]}}}""");
        Assert.Equal(new[] { "$.c.n" }, Taken(clicked));
    }

    [Fact]
    public void Lists_start_ticked_if_there_is_nothing_else()
    {
        Assert.Equal(new[] { "$.a", "$.b" }, Taken(OfPayment(null, """{"payment":{"a":[1],"b":[2]}}""")));
        Assert.Equal(new[] { "$.cards.list" }, Taken(OfPayment(KeyPick.Below("cards"), Payment, """{"payment":{"cards":{"list":[1]}}}""")));
    }

    [Fact]
    public void The_limits_of_the_columns_are_in_the_notes()
    {
        var notes = OfPayment(null, Payment).Notes;
        Assert.Contains("In a column that isn't text, an empty text becomes NULL, and extra decimals are rounded.", notes);
        Assert.Contains("In a text column, a shorter type cuts the text, and a text over 4,000 characters becomes NULL.", notes);
    }

    [Fact]
    public void Bad_json_gives_a_note()
    {
        const string note = "Some rows don't hold valid JSON. Their fields are NULL.";
        Assert.Contains(note, OfPayment(null, Payment, "").Notes);
        Assert.DoesNotContain(note, OfPayment(null, Payment, null).Notes);
    }

    [Fact]
    public void Title_and_heading()
    {
        var payment = OfPayment(null, Payment);
        Assert.Equal("Extract Payload → payment — LeanSQL", payment.Title("Payload"));
        Assert.Equal("Fields of payment", Assert.Single(payment.Lists).Heading);

        var root = Query(Array.Empty<string>(), null, Payment);
        Assert.Equal("Extract Payload — LeanSQL", root.Title("Payload"));
        Assert.Equal("Fields of the JSON", Assert.Single(root.Lists).Heading);
        Assert.Contains("$.payment.price", root.Fields.Select(f => f.Path));
    }

    [Fact]
    public void Types_to_select()
    {
        var text = TypeGuess.FieldChoices("nvarchar(4000)");
        Assert.Equal("nvarchar(4000)", text[0]);
        Assert.Contains("nvarchar(50)", text);
        Assert.DoesNotContain("nvarchar(max)", text);
        Assert.DoesNotContain(TypeGuess.Json, text);
        Assert.Equal(TypeGuess.Json, Assert.Single(TypeGuess.FieldChoices(TypeGuess.Json)));
    }

    [Fact]
    public void Option_of_an_object_query()
    {
        var option = OfPayment(null, Payment).Option;
        Assert.Equal("Values that don't fit the type", option.Heading);
        Assert.Equal(("Stop with an error · CAST", "Become NULL · TRY_CAST"), (option.Off, option.On));
        Assert.False(option.IsOn);
    }
}
