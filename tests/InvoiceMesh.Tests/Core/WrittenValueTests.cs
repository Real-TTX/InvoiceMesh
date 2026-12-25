using System.Globalization;
using System.Text.Json.Nodes;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;

namespace InvoiceMesh.Tests.Core;

/// <summary>Numbers and dates written the German, English or French way: read right, or refused with a reason. Never multiplied by ten.</summary>
public class WrittenValueTests
{
    [Theory]
    [InlineData("2,5", "2.5")]
    [InlineData("154,70", "154.70")]
    [InlineData("1.250,75", "1250.75")]
    [InlineData("1,250.75", "1250.75")]
    [InlineData("0,5", "0.5")]
    [InlineData("0,125", "0.125")]
    [InlineData("1.234.567", "1234567")]
    [InlineData("1 234,56 €", "1234.56")]
    [InlineData("1 234,56", "1234.56")]
    [InlineData("1'234.50 CHF", "1234.50")]
    [InlineData("EUR 60.00", "60.00")]
    [InlineData("60,00 EUR", "60.00")]
    [InlineData("19 %", "19")]
    [InlineData("-12,00", "-12.00")]
    [InlineData("12,00-", "-12.00")]
    [InlineData("(12,00)", "-12.00")]
    [InlineData("- 12,00 €", "-12.00")]
    [InlineData("1234.567", "1234.567")]
    public void A_number_is_read_the_way_it_was_written(string text, string expected)
    {
        Assert.True(WrittenNumber.TryRead(text, Notation.Unknown, out var value, out var problem), problem);
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), value);
    }

    [Theory]
    [InlineData("KST 47-12")]
    [InlineData("12 Stück")]
    [InlineData("RE-2026-0815")]
    [InlineData("1.2.3")]
    [InlineData("12.34.567")]
    [InlineData("1,2,3")]
    [InlineData("10,00 20,00")]
    [InlineData("--5")]
    [InlineData("€")]
    [InlineData("")]
    public void A_text_that_is_no_number_stays_a_text(string text)
    {
        Assert.False(WrittenNumber.TryRead(text, Notation.Unknown, out _, out var problem));
        Assert.Contains("ist keine Zahl", problem);
    }

    [Theory]
    [InlineData("1.250")]
    [InlineData("1,000")]
    [InlineData("12.500 €")]
    public void What_can_be_two_numbers_is_refused_and_not_guessed(string text)
    {
        Assert.False(WrittenNumber.TryRead(text, Notation.Unknown, out _, out var problem));
        Assert.Contains("nicht eindeutig", problem);
    }

    [Fact]
    public void Who_wrote_it_makes_a_number_certain()
    {
        Assert.True(WrittenNumber.TryRead("1.250", Notation.Plain, out var xml, out _));
        Assert.True(WrittenNumber.TryRead("1.250", Notation.German, out var typed, out _));
        Assert.True(WrittenNumber.TryRead("1.250", ',', out var comma, out _));
        Assert.True(WrittenNumber.TryRead("1.250", '.', out var dot, out _));
        Assert.Equal([1.25m, 1250m, 1250m, 1.25m], new[] { xml, typed, comma, dot });
        Assert.False(WrittenNumber.TryRead("12.5", ',', out _, out _)); // no group of three: the separator that was named is not the one that is there
    }

    [Theory]
    [InlineData("2026-10-18")]
    [InlineData("2026-10-18T23:30:00+02:00")]
    [InlineData("20261018")]
    [InlineData("18.10.2026")]
    [InlineData("18.10.26")]
    [InlineData("18/10/2026")]
    [InlineData("10/18/2026")]
    [InlineData("18. Oktober 2026")]
    [InlineData("Sonntag, 18. Oktober 2026")]
    [InlineData("18 octobre 2026")]
    [InlineData("October 18, 2026")]
    [InlineData("18th October 2026")]
    public void A_date_is_read_the_way_it_was_written(string text)
    {
        Assert.True(WrittenDate.TryRead(text, Notation.Unknown, out var date, out var problem), problem);
        Assert.Equal(new DateOnly(2026, 10, 18), date);
    }

    [Theory]
    [InlineData("KST 18.10.2026", "kein Datum")]
    [InlineData("31.02.2026", "kein Datum")]
    [InlineData("gestern", "kein Datum")]
    [InlineData("10/11/2026", "nicht eindeutig")]
    public void What_is_no_certain_date_is_refused(string text, string reason)
    {
        Assert.False(WrittenDate.TryRead(text, Notation.Unknown, out _, out var problem));
        Assert.Contains(reason, problem);
    }

    [Fact]
    public void A_person_writes_the_day_first()
    {
        Assert.True(WrittenDate.TryRead("10/11/2026", Notation.German, out var date, out _));
        Assert.Equal(new DateOnly(2026, 11, 10), date);
    }

    [Theory]
    [InlineData(FieldType.Integer, "2,5", null)]
    [InlineData(FieldType.Integer, "154,70", null)]
    [InlineData(FieldType.Integer, "10", "10")]
    [InlineData(FieldType.Integer, "10,00", "10")]
    [InlineData(FieldType.Decimal, "2,5", "2.5")]
    [InlineData(FieldType.Money, "KST 47-12", null)]
    [InlineData(FieldType.Percent, "19 %", "19")]
    [InlineData(FieldType.Boolean, "vielleicht", null)]
    public void A_field_takes_what_fits_its_type(FieldType type, string text, string? expected)
    {
        var field = new SchemaField { Key = "x", Label = "X", Type = type };
        var fits = FieldValues.TryConvert(field, text, Notation.Unknown, out var value, out var message);

        Assert.Equal(expected is not null, fits);
        Assert.Equal(expected, FieldValues.AsText(value));
        Assert.Equal(expected is null, message is not null);
    }

    [Theory]
    [InlineData("multiply", "2,5", "0,5", null, "1.25")]
    [InlineData("multiply", "154,70", "-1", null, "-154.7")]
    [InlineData("multiply", "1.250,75", "0.01", null, "12.5075")]
    [InlineData("multiply", "10", "0,5", null, "5")]
    [InlineData("round", "154,7051", "2", null, "154.71")]
    [InlineData("number", "1.250", ",", null, "1250")]
    [InlineData("number", "1.250", ".", null, "1.25")]
    [InlineData("text", "RE-2026-1", "RE-", null, "2026-1")]
    [InlineData("text", "a.b.c", ".", " ", "a b c")]
    [InlineData("map", "381", "380 = Rechnung\n381 = Gutschrift; Storno", null, "Gutschrift; Storno")]
    [InlineData("split", "RE-2026-0815", "-", "-1", "0815")]
    [InlineData("prefix", "0815", "RE ", null, "RE 0815")]
    [InlineData("date", "10/11/2026", Transforms.DayFirst, null, "2026-11-10")]
    [InlineData("date", "10/11/2026", Transforms.MonthFirst, null, "2026-10-11")]
    [InlineData("date", "18 octobre 2026", Transforms.DayFirst, null, "2026-10-18")]
    public void Changes_of_a_value(string op, string value, string? arg, string? arg2, string expected)
    {
        Assert.Equal(expected, Transforms.Apply(value, new TransformStep { Op = op, Arg = arg, Arg2 = arg2 }, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("multiply", "KST 47-12", "2")]
    [InlineData("round", "KST 47-12", "2")]
    [InlineData("number", "KST 47-12", null)]
    [InlineData("number", "KST 47-12", ",")]
    public void A_change_never_turns_letters_into_a_number(string op, string value, string? arg)
    {
        Assert.Equal(value, Transforms.Apply(value, new TransformStep { Op = op, Arg = arg }, out var error));
        Assert.Contains("keine Zahl", error);
    }

    [Theory]
    [InlineData("multiply", "zwei", null)]
    [InlineData("replace", "(", null)]
    [InlineData("map", "ohne Gleichheitszeichen", null)]
    [InlineData("round", "11", null)]
    [InlineData("substring", "a", null)]
    [InlineData("prefix", "", null)]
    [InlineData("zaubern", null, null)]
    public void A_change_that_cannot_work_is_found_before_a_document_comes(string op, string? arg, string? arg2)
        => Assert.NotNull(Transforms.Problem(new TransformStep { Op = op, Arg = arg, Arg2 = arg2 }));

    [Fact]
    public void Every_change_has_a_name_and_describes_itself()
    {
        Assert.All(Transforms.All, t => Assert.False(string.IsNullOrWhiteSpace(Transforms.Describe(new TransformStep { Op = t.Op, Arg = "1", Arg2 = "2" }))));
        Assert.Equal("„RE-“ entfernen", Transforms.Describe(new TransformStep { Op = "text", Arg = "RE-" }));
    }

    [Fact]
    public void The_data_are_written_in_the_order_of_the_schema()
    {
        var schema = new SchemaDefinition
        {
            Groups =
            [
                new SchemaGroup { Key = "rechnung", Label = "Rechnung", Fields = [new SchemaField { Key = "rechnungsnummer" }, new SchemaField { Key = "id" }] },
                new SchemaGroup { Key = "a", Label = "A", Repeating = true, Fields = [new SchemaField { Key = "menge" }, new SchemaField { Key = "b" }] },
            ],
        };
        var stored = (JsonObject)JsonNode.Parse("""{"a":[{"b":1,"menge":2}],"rechnung":{"id":"7","rechnungsnummer":"RE-1"}}""")!; // the order of jsonb: short names first

        Assert.Equal("""{"rechnung":{"rechnungsnummer":"RE-1","id":"7"},"a":[{"menge":2,"b":1}]}""", SchemaData.Ordered(schema, stored).ToJsonString());
    }
}
