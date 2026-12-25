using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Output;

namespace InvoiceMesh.Tests.Core;

public class ExportTests
{
    private static async Task<List<ExportRecord>> RecordsAsync()
    {
        var list = new List<ExportRecord>();
        long id = 1;
        foreach (var sample in new[] { "xrechnung-ubl.xml", "facturx-en16931.xml" })
        {
            var r = await new InvoiceReader(new SpecificationRegistry()).ReadAsync(Samples.Bytes(sample), sample);
            var data = MappingEngine.Run(Defaults.Schema(), Defaults.Mapping(), new MappingInput { Semantic = r.Semantic, Raw = r.SourceFields }).Data;
            list.Add(new ExportRecord(id++, sample, data));
        }

        return list;
    }

    [Fact]
    public async Task Json_keeps_the_nesting_of_the_schema()
    {
        var (bytes, type, ext) = Exporter.Write(await RecordsAsync(), Defaults.Schema(), new ExportOptions { Format = ExportFormat.Json, Groups = ["invoice", "lines"] });
        var array = JsonNode.Parse(bytes)!.AsArray();

        Assert.Equal("json", ext);
        Assert.Equal(2, array.Count);
        Assert.Equal("RE-2026-0815", (string)array[0]!["invoice"]!["number"]!);
        Assert.Equal(2, array[1]!["lines"]!.AsArray().Count);
        Assert.Null(array[0]!["seller"]);
        Assert.StartsWith("application/json", type, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_one_row_per_line_with_german_decimals()
    {
        var options = new ExportOptions { Format = ExportFormat.Csv, CsvLayout = CsvLayout.ItemPerRow, RowGroup = "lines", Groups = ["invoice", "totals", "lines"], Exclude = ["invoice.note"] };
        var text = Encoding.UTF8.GetString(Exporter.Write(await RecordsAsync(), Defaults.Schema(), options).Bytes).TrimStart('﻿');
        var rows = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length > 1 ? text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries) : text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(5, rows.Length);
        Assert.StartsWith("id;invoice.number;", rows[0], StringComparison.Ordinal);
        Assert.DoesNotContain("invoice.note", rows[0], StringComparison.Ordinal);
        Assert.Contains("1243,5", rows[1], StringComparison.Ordinal);
        Assert.Contains("Café en grains 500 g", rows[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_cells_cannot_become_formulas()
    {
        var records = await RecordsAsync();
        records[0].Data["invoice"]!["note"] = "=HYPERLINK(\"http://x\")";
        var text = Encoding.UTF8.GetString(Exporter.Write(records, Defaults.Schema(), new ExportOptions { Format = ExportFormat.Csv, Groups = ["invoice"] }).Bytes);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Xml_uses_the_configured_element_names()
    {
        var bytes = Exporter.Write(await RecordsAsync(), Defaults.Schema(), new ExportOptions { Format = ExportFormat.Xml, XmlRoot = "Rechnungen", XmlInvoice = "Rechnung", XmlItem = "Position" }).Bytes;
        var root = XDocument.Parse(Encoding.UTF8.GetString(bytes)).Root!;

        Assert.Equal("Rechnungen", root.Name.LocalName);
        Assert.Equal(2, root.Elements("Rechnung").Count());
        Assert.Equal("RE-2026-0815", root.Element("Rechnung")!.Element("invoice")!.Element("number")!.Value);
        Assert.Equal(2, root.Element("Rechnung")!.Element("lines")!.Elements("Position").Count());
    }

    private static string Text(ExportOptions options, List<ExportRecord> records)
        => Encoding.UTF8.GetString(Exporter.Write(records, Defaults.Schema(), options).Bytes).TrimStart('\uFEFF');

    [Theory]
    [InlineData("+49 (0)30 1234-56", "+49 (0)30 1234-56")]
    [InlineData("+49301234", "+49301234")]
    [InlineData("-", "-")]
    [InlineData("+cmd|' /C calc'!A0", "'+cmd|' /C calc'!A0")]
    [InlineData("-2+3+cmd|' /C calc'!A0", "'-2+3+cmd|' /C calc'!A0")]
    [InlineData("@SUM(1+1)*2", "'@SUM(1+1)*2")]
    public async Task A_telephone_number_stays_as_it_is_and_a_formula_does_not_run(string value, string expected)
    {
        var records = await RecordsAsync();
        records[0].Data["seller"]!["phone"] = value;
        var options = new ExportOptions { Format = ExportFormat.Csv, Columns = ["seller.phone"], CsvDelimiter = "|" };
        var cell = expected.Contains('|', StringComparison.Ordinal) ? $"\"{expected}\"" : expected;
        Assert.Contains($"1|{cell}\r\n", Text(options, records), StringComparison.Ordinal);

        options.CsvExcelSafe = false;
        Assert.DoesNotContain("'" + value, Text(options, records), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CsvEncoding.Utf8Bom, new byte[] { 0xEF, 0xBB, 0xBF }, "utf-8")]
    [InlineData(CsvEncoding.Utf8, new byte[] { (byte)'i', (byte)'d' }, "utf-8")]
    [InlineData(CsvEncoding.Windows1252, new byte[] { (byte)'i', (byte)'d' }, "windows-1252")]
    public async Task Csv_is_written_in_the_encoding_that_was_chosen(CsvEncoding encoding, byte[] start, string charset)
    {
        var records = await RecordsAsync();
        records[0].Data["seller"]!["name"] = "Müller & Söhne €";
        var (bytes, type, _) = Exporter.Write(records, Defaults.Schema(), new ExportOptions { Format = ExportFormat.Csv, Columns = ["seller.name"], CsvEncoding = encoding });
        Assert.Equal(start, bytes[..start.Length]);
        Assert.Equal($"text/csv; charset={charset}", type);
        var decoded = encoding == CsvEncoding.Windows1252 ? CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes) : Encoding.UTF8.GetString(bytes);
        Assert.Contains("1;Müller & Söhne €", decoded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_writes_dates_and_numbers_the_German_or_the_international_way_with_any_separator()
    {
        var records = await RecordsAsync();
        var options = new ExportOptions { Format = ExportFormat.Csv, Columns = ["invoice.issueDate", "totals.grossTotal"], CsvDelimiter = "\t", CsvDates = CsvDates.German };
        var german = Text(options, records).Split("\r\n")[1].Split('\t');
        Assert.Matches(@"^\d{2}\.\d{2}\.\d{4}$", german[1]);
        Assert.Contains(',', german[2]);

        options.CsvDates = CsvDates.Iso;
        options.CsvDecimalSeparator = ".";
        var iso = Text(options, records).Split("\r\n")[1].Split('\t');
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", iso[1]);
        Assert.Contains('.', iso[2]);
    }

    [Fact]
    public async Task Columns_come_in_the_order_they_were_given_in_every_format()
    {
        var records = await RecordsAsync();
        var options = new ExportOptions { Format = ExportFormat.Csv, Columns = ["seller.name", "invoice.number", "gibt.esnicht", "seller.vatId"] };
        Assert.StartsWith("id;seller.name;invoice.number;seller.vatId\r\n", Text(options, records), StringComparison.Ordinal);

        options.Format = ExportFormat.Json;
        var first = JsonNode.Parse(Text(options, records))!.AsArray()[0]!.AsObject();
        Assert.Equal(["id", "seller", "invoice"], first.Select(p => p.Key));
        Assert.Equal(["name", "vatId"], first["seller"]!.AsObject().Select(p => p.Key));

        options.Format = ExportFormat.Xml;
        Assert.Equal(["seller", "invoice"], XDocument.Parse(Text(options, records)).Root!.Elements().First().Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public async Task A_control_character_in_one_document_does_not_break_the_export_of_all()
    {
        // a vertical tab, as the text of a PDF may have it, half a surrogate pair, and an emoji that is a whole one
        var records = await RecordsAsync();
        records[0].Data["seller"]!["name"] = "Muster\u000B GmbH\uD83D \uD83D\uDE00";
        var name = XDocument.Parse(Text(new ExportOptions { Format = ExportFormat.Xml }, records)).Root!.Elements().First().Element("seller")!.Element("name")!.Value;
        Assert.Equal("Muster GmbH \uD83D\uDE00", name);
        Assert.Contains("1;Muster GmbH \uD83D\uDE00\r\n", Text(new ExportOptions { Format = ExportFormat.Csv, Columns = ["seller.name"] }, records), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_document_that_is_delivered_again_is_marked_in_every_format()
    {
        var records = await RecordsAsync();
        records[1] = records[1] with { Change = ExportChange.Changed };
        var options = new ExportOptions { Format = ExportFormat.Csv, Columns = ["invoice.number"], MarkChanges = true };
        var rows = Text(options, records).Split("\r\n");
        Assert.Equal("id;invoice.number;change", rows[0]);
        Assert.EndsWith(";new", rows[1], StringComparison.Ordinal);
        Assert.EndsWith(";changed", rows[2], StringComparison.Ordinal);

        options.Format = ExportFormat.Json;
        Assert.Equal("changed", (string)JsonNode.Parse(Text(options, records))!.AsArray()[1]!["change"]!);
        options.Format = ExportFormat.Xml;
        Assert.Equal("changed", XDocument.Parse(Text(options, records)).Root!.Elements().Last().Attribute("change")!.Value);
    }

    [Fact]
    public async Task The_fingerprint_changes_with_the_values_the_export_holds_and_with_nothing_else()
    {
        var data = (await RecordsAsync())[0].Data;
        var options = new ExportOptions { Format = ExportFormat.Csv, Columns = ["invoice.number", "lines.name"] };
        var before = Exporter.Fingerprint(data, Defaults.Schema(), options);

        data["seller"]!["name"] = "Anders";
        data["invoice"]!["note"] = null;
        Assert.Equal(before, Exporter.Fingerprint(data, Defaults.Schema(), options));
        data["lines"]![1]!["name"] = "Anders";
        Assert.NotEqual(before, Exporter.Fingerprint(data, Defaults.Schema(), options));
    }

    [Fact]
    public async Task The_preview_has_the_first_rows_and_the_number_of_all()
    {
        var options = new ExportOptions { Format = ExportFormat.Csv, CsvLayout = CsvLayout.ItemPerRow, RowGroup = "lines", CsvLabels = true, Columns = ["lines.name", "invoice.number"] };
        var table = Exporter.Table(await RecordsAsync(), Defaults.Schema(), options, 3);
        Assert.Equal(3, table.Head.Count);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(4, table.RowCount);
        Assert.Equal("RE-2026-0815", table.Rows[0][2]);
    }

    [Fact]
    public void The_choice_of_the_fields_goes_there_and_back()
    {
        var schema = Defaults.Schema();
        var all = ExportColumns.Of(schema, new ExportOptions());
        Assert.All(all, c => Assert.True(c.Chosen));
        Assert.Empty(ExportColumns.From(schema, all.Select(c => c.Key)));

        // another order is a choice, unknown keys are not
        var chosen = ExportColumns.From(schema, ["seller.name", "gibt.esnicht", "invoice.number", "seller.name"]);
        Assert.Equal(["seller.name", "invoice.number"], chosen);
        var list = ExportColumns.Of(schema, new ExportOptions { Columns = chosen });
        Assert.Equal(["seller.name", "invoice.number"], list.Where(c => c.Chosen).Select(c => c.Key));
        Assert.Equal(["seller.name", "invoice.number"], list.Take(2).Select(c => c.Key));
        Assert.Equal(all.Count, list.Count);

        // a profile made before there was one list (groups and exceptions) shows the same fields
        var old = ExportColumns.Of(schema, new ExportOptions { Groups = ["invoice"], Exclude = ["invoice.note"] });
        Assert.All(old.Where(c => c.Chosen), c => Assert.StartsWith("invoice.", c.Key, StringComparison.Ordinal));
        Assert.False(old.Single(c => c.Key == "invoice.note").Chosen);
    }

    [Fact]
    public void A_table_says_which_lists_it_cannot_hold()
    {
        var schema = Defaults.Schema();
        var lines = schema.Groups.Single(g => g.Key == "lines").Label;
        Assert.Contains(lines, ExportColumns.LeftOut(schema, new ExportOptions { Format = ExportFormat.Csv }));
        Assert.DoesNotContain(lines, ExportColumns.LeftOut(schema, new ExportOptions { Format = ExportFormat.Csv, CsvLayout = CsvLayout.ItemPerRow, RowGroup = "lines" }));
        Assert.Empty(ExportColumns.LeftOut(schema, new ExportOptions { Format = ExportFormat.Csv, Columns = ["invoice.number"] }));
        Assert.Empty(ExportColumns.LeftOut(schema, new ExportOptions { Format = ExportFormat.Json }));
    }
}
