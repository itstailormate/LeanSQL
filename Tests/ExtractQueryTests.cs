using LeanSQL.Builder.OpenJson;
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
            ObjectKeys.Read(rows, members), members, pick);

    private static ExtractQuery OfPayment(KeyPick? pick, params string?[] rows) => Query(new[] { "payment" }, pick, rows);

    private static KeyPick Clicked(string path) => new(new[] { path }, WithNested: true);

    private static string[] Taken(ExtractQuery q) => q.Fields.Where(f => f.Take).Select(f => f.Path).ToArray();

    [Fact]
    public void Types_of_the_fields() =>
        Assert.Equal(new[] { "datetimeoffset", "decimal(18,2)", "nvarchar(4000)", "nvarchar(4000)", TypeGuess.Fragment },
            OfPayment(null, Payment).Fields.Select(f => f.Type));

    [Fact]
    public void All_fields_are_ticked_but_lists()
    {
        var q = OfPayment(null, Payment);
        Assert.Equal(new[] { "$.date", "$.price", "$.method", "$.cards" }, Taken(q));
        Assert.Equal(new[] { true, false }, q.Kept.Select(k => k.Keep));
    }

    [Fact]
    public void Pick_ticks_one_field() => Assert.Equal(new[] { "$.price" }, Taken(OfPayment(Clicked("$.price"), Payment)));

    [Fact]
    public void Nested_objects_unpack()
    {
        var field = Assert.Single(OfPayment(null, """{"payment":{"customer":{"name":"x"}}}""").Fields);
        Assert.Equal(("$.customer.name", "CustomerName"), (field.Path, field.Name));
    }

    [Fact]
    public void Share_counts_every_row()
    {
        var price = OfPayment(null, Payment, null, "{}", """{"payment":[{"price":1}]}""", """{"payment":5}""").Fields.Single(f => f.Path == "$.price");
        Assert.Equal((1, 5), (price.Found, price.Items));
    }

    [Fact]
    public void Clicked_null_that_is_an_object_elsewhere() =>
        Assert.Equal(new[] { "$.cards.code" }, Taken(OfPayment(Clicked("$.cards"), Payment, """{"payment":{"cards":{"code":"x"}}}""")));

    [Fact]
    public void Clicked_null_that_is_a_list_elsewhere()
    {
        var q = OfPayment(Clicked("$.cards"), Payment, """{"payment":{"cards":[1]}}""");
        Assert.Equal(new[] { "$.cards" }, Taken(q));
        Assert.Equal(TypeGuess.Fragment, q.Fields.Single(f => f.Take).Type);
    }

    [Fact]
    public void Text_over_4000_characters_starts_unticked()
    {
        static string Note(int length) => """{"payment":{"note":"@"}}""".Replace("@", new string('x', length));
        const string note = "note is longer than 4,000 characters in some rows. JSON_VALUE returns NULL for those values.";

        Assert.Empty(Taken(OfPayment(null, Note(4001))));
        Assert.Empty(Taken(OfPayment(Clicked("$.note"), Note(4001))));
        Assert.Contains(note, OfPayment(null, Note(4001)).Notes);

        Assert.Equal(new[] { "$.note" }, Taken(OfPayment(null, Note(4000))));
        Assert.DoesNotContain(note, OfPayment(null, Note(4000)).Notes);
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
        Assert.Equal(TypeGuess.Fragment, Assert.Single(TypeGuess.FieldChoices(TypeGuess.Fragment)));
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
