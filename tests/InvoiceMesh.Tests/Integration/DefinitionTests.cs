using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>
/// The fields and where their values come from: the draft, putting it in force, what follows it, and the pages. Every test works on a list of fields of its own, a copy of the standard one,
/// so that the documents of the other tests keep theirs.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class DefinitionTests(AppFixture app) : IClassFixture<AppFixture>
{
    private Task<T> EditorAsync<T>(Func<DefinitionEditor, Task<T>> action) => app.WithScopeAsync(sp => action(sp.GetRequiredService<DefinitionEditor>()));

    private Task EditorAsync(Func<DefinitionEditor, Task> action) => app.WithScopeAsync(sp => action(sp.GetRequiredService<DefinitionEditor>()));

    private async Task<long> CopyAsync(string name, bool activate = true)
    {
        await app.EnsureAdminAsync();
        var standard = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<DefinitionService>().DefaultSchemaAsync()).Id);
        var id = await EditorAsync(async e => (await e.CopyAsync(standard, name)).Id);
        if (activate)
        {
            await EditorAsync(e => e.ActivateAsync(id, null));
        }

        return id;
    }

    /// <summary>A processed document whose data are in the fields of this list.</summary>
    private async Task<long> DocumentAsync(string name, long schemaId)
    {
        var (doc, _) = await app.CreateDocumentAsync(name);
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.RenormalizeAsync((await invoices.LoadAsync(doc.Id))!.Doc, schemaId);
        });
        return doc.Id;
    }

    private Task<InvoiceContext> LoadAsync(long doc, int? state = null) => app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().LoadAsync(doc, default, state))!);

    private async Task<string?> ValueAsync(long doc, string target) => InvoiceService.FieldText((await LoadAsync(doc)).Data, target);

    /// <summary>The documents are brought up to date in the background: waits until nothing is left to do.</summary>
    private async Task UpToDateAsync(long schemaId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while ((await app.WithScopeAsync(sp => sp.GetRequiredService<OutdatedDocuments>().IdsAsync(schemaId, withFailed: true))).Count > 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The documents were not brought up to date in time.");
            await Task.Delay(200);
        }
    }

    private async Task<HttpClient> AdminAsync()
    {
        await app.EnsureAdminAsync();
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        return client;
    }

    // ------------------------------------------------------------------------------------------------ the draft and what follows it

    [DatabaseFact]
    public async Task A_new_field_reaches_the_documents_by_itself_once_it_is_active_and_the_earlier_data_stay()
    {
        var schema = await CopyAsync("Neues Feld");
        var doc = await DocumentAsync("NeuesFeld", schema);
        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.Schema.Group("invoice")!.Fields.Add(new SchemaField { Key = "costCenter", Label = "Kostenstelle", DefaultValue = "K-100" })));
        var before = await LoadAsync(doc);
        Assert.Null(InvoiceService.FieldText(before.Data, "invoice.costCenter"));

        await EditorAsync(e => e.ActivateAsync(schema, "Kostenstelle"));
        await UpToDateAsync(schema);

        var after = await LoadAsync(doc);
        Assert.Equal("K-100", InvoiceService.FieldText(after.Data, "invoice.costCenter"));
        Assert.NotEqual(before.Revision!.Id, after.Revision!.Id);
        Assert.False(after.IsOldRevision);
        Assert.Equal(ProcessingStatus.Processed, after.Doc.ProcessingStatus);

        // the data as they were can still be opened, on the page and as a file
        var old = await LoadAsync(doc, before.Revision.Number);
        Assert.True(old.IsOldRevision);
        Assert.Null(InvoiceService.FieldText(old.Data, "invoice.costCenter"));
        using var client = await AdminAsync();
        Assert.Contains("Inzwischen gelten neuere Daten", await AppFixture.TextAsync(client, $"/Invoices/Data?id={doc}&stand={before.Revision.Number}"));
        Assert.DoesNotContain("K-100", await client.GetStringAsync($"/files/{doc}/normalized.json?revision={before.Revision.Number}"));
        Assert.Contains("K-100", await client.GetStringAsync($"/files/{doc}/normalized.json"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Invoices/Data?id={doc}&stand=999")).StatusCode);
    }

    [DatabaseFact]
    public async Task A_new_technical_name_carries_the_source_the_corrections_and_the_exports_along()
    {
        var schema = await CopyAsync("Umbenennen");
        var doc = await DocumentAsync("Umbenennen", schema);
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.CorrectAsync((await invoices.LoadAsync(doc))!.Doc, CorrectionScope.Target, new Dictionary<string, string?> { ["invoice.note"] = "von Hand", ["lines[1].name"] = "Buch" }, null, schema);
            var db = sp.GetRequiredService<ImDbContext>();
            db.ExportProfile.Add(new ExportProfile { Name = "Umbenennen", TargetSchemaId = schema, OptionsJson = CoreJson.Serialize(new ExportOptions { Groups = ["invoice", "lines"], Exclude = ["invoice.number", "lines.name"], RowGroup = "lines" }) });
            await db.SaveChangesAsync();
        });

        // two steps of the draft, one of them over a name that was never in force
        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.RenameField(edit.Schema.Group("invoice")!, edit.Schema.Find("invoice.number")!.Value.Field, "zwischen")));
        await EditorAsync(e => e.EditAsync(schema, null, edit =>
        {
            edit.RenameField(edit.Schema.Group("invoice")!, edit.Schema.Find("invoice.zwischen")!.Value.Field, "belegnummer");
            edit.RenameField(edit.Schema.Group("invoice")!, edit.Schema.Find("invoice.note")!.Value.Field, "comment");
            edit.RenameGroup(edit.Schema.Group("lines")!, "positionen");
        }));
        Assert.Equal("von Hand", await ValueAsync(doc, "invoice.note"));
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);

        var after = await LoadAsync(doc);
        Assert.Equal("RE-Umbenennen", InvoiceService.FieldText(after.Data, "invoice.belegnummer"));
        Assert.Equal("von Hand", InvoiceService.FieldText(after.Data, "invoice.comment"));
        Assert.Contains(after.Report!.Fields, f => f.Address == "positionen[1].name" && f.Value == "Buch" && f.Status == FieldStatus.Manual);
        Assert.Empty(after.Report.UnusedCorrections);
        Assert.Equal(["invoice.comment", "positionen[1].name"], after.Corrections.Where(c => c.Scope == CorrectionScope.Target).Select(c => c.Key).Order());
        var options = await app.WithScopeAsync(async sp => ExportService.Options(await sp.GetRequiredService<ImDbContext>().ExportProfile.FirstAsync(p => p.Name == "Umbenennen")));
        Assert.Equal(["invoice", "positionen"], options.Groups);
        Assert.Equal(["invoice.belegnummer", "positionen.name"], options.Exclude);
        Assert.Equal("positionen", options.RowGroup);
    }

    [DatabaseFact]
    public async Task A_field_that_is_deleted_takes_its_sources_along_and_the_draft_can_be_put_in_force()
    {
        var schema = await CopyAsync("Feld weg");
        var doc = await DocumentAsync("FeldWeg", schema);
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.CorrectAsync((await invoices.LoadAsync(doc))!.Doc, CorrectionScope.Target, new Dictionary<string, string?> { ["invoice.note"] = "von Hand", ["taxes[1].rate"] = "7" }, null, schema);
        });
        await EditorAsync(e => e.EditAsync(schema, null, edit =>
        {
            edit.Schema.Group("invoice")!.Fields.RemoveAll(f => f.Key == "note");
            edit.Schema.Groups.RemoveAll(g => g.Key == "taxes");
        }));
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);

        var work = await EditorAsync(e => e.WorkAsync(schema));
        Assert.Empty(work!.Mapping.Definition.RulesFor("invoice.note"));
        Assert.DoesNotContain(work.Mapping.Definition.Rules, r => r.Target.StartsWith("taxes.", StringComparison.Ordinal));
        Assert.Null(work.Mapping.Definition.CollectionOf("taxes"));
        Assert.Empty(MappingCheck.Problems(work.Definition, work.Mapping.Definition));
        var after = await LoadAsync(doc);
        Assert.False(after.Data!.ContainsKey("taxes"));
        Assert.Equal(ProcessingStatus.Processed, after.Doc.ProcessingStatus);

        // what was set by hand ended with the fields; the history of the document names them as they were called
        Assert.Empty(after.Report!.UnusedCorrections);
        Assert.Empty(after.ActiveCorrections());
        Assert.Equal(["7", "von Hand"], after.Corrections.Where(c => !c.Reverted).Select(c => c.Value).Order());
        Assert.Equal(["Feld gelöscht", "Feld gelöscht"], after.Corrections.Where(c => c.Reverted).Select(c => c.Reason));
        using var client = await AdminAsync();
        var history = await AppFixture.TextAsync(client, $"/Invoices/History?id={doc}");
        Assert.Contains("Rechnung: Bemerkung", history);
        Assert.Contains("Steuern 1: Satz", history);
        Assert.Contains("Feld gelöscht", history);
        Assert.DoesNotContain("handler=Revert", history);
    }

    [DatabaseFact]
    public async Task A_new_field_with_the_name_of_a_deleted_one_does_not_take_over_what_was_set_by_hand()
    {
        var schema = await CopyAsync("Name wieder da");
        var doc = await DocumentAsync("NameWieder", schema);
        await SetAsync(doc, CorrectionScope.Target, schema, new() { ["invoice.note"] = "von Hand", ["invoice.number"] = "bleibt" });
        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.Schema.Group("invoice")!.Fields.RemoveAll(f => f.Key == "note")));
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);

        await EditorAsync(e => e.EditAsync(schema, null, edit =>
        {
            edit.Schema.Group("invoice")!.Fields.Add(new SchemaField { Key = "note", Label = "Verkäufer" });
            edit.Mapping.SetRules("invoice.note", [new MappingRule { Target = "invoice.note", Sources = ["bt:BT-27"] }]);
        }));
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);

        Assert.Equal("Nordlicht IT GmbH", await ValueAsync(doc, "invoice.note"));
        Assert.Equal("bleibt", await ValueAsync(doc, "invoice.number"));

        // another field takes over the name of a deleted one in the same step: it brings its own value along
        await SetAsync(doc, CorrectionScope.Target, schema, new() { ["invoice.note"] = "vom gelöschten Feld" });
        await EditorAsync(e => e.EditAsync(schema, null, edit =>
        {
            edit.Schema.Group("invoice")!.Fields.RemoveAll(f => f.Key == "note");
            edit.RenameField(edit.Schema.Group("invoice")!, edit.Schema.Find("invoice.number")!.Value.Field, "note");
        }));
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);
        Assert.Equal("bleibt", await ValueAsync(doc, "invoice.note"));
    }

    private Task SetAsync(long doc, CorrectionScope scope, long? schema, Dictionary<string, string?> values) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        await invoices.CorrectAsync((await invoices.LoadAsync(doc))!.Doc, scope, values, null, schema);
    });

    [DatabaseFact]
    public async Task What_was_made_of_the_invoice_stays_current_when_only_the_fields_change()
    {
        var schema = await CopyAsync("Dateien");
        var doc = await DocumentAsync("Dateien", schema);
        var before = await LoadAsync(doc);
        Assert.Equal([GeneratedKind.Pdf, GeneratedKind.XRechnungUbl], before.Files.Select(f => f.Kind).OrderBy(k => k.ToString()));
        Assert.All(before.Files, f => Assert.True(before.IsCurrent(f)));
        var ids = before.Files.Select(f => f.Id).ToList();
        var token = await app.WithScopeAsync(async sp =>
        {
            var tracked = await sp.GetRequiredService<ImDbContext>().Invoice.FirstAsync(i => i.Id == doc);
            return (await sp.GetRequiredService<ShareService>().CreateAsync(tracked, false, true, "Rechnung", null, 7, null, null)).Token;
        });
        using var program = app.NewClient();
        program.DefaultRequestHeaders.Authorization = new("Bearer", await app.WithScopeAsync(async sp => (await sp.GetRequiredService<ApiKeyService>().CreateAsync("Dateien", false, true, null)).Plain));

        // the label of a field, a value set by hand in the field list, the data made again: the invoice says the same as before
        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.Schema.Find("invoice.number")!.Value.Field.Label = "Belegnummer"));
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);
        await SetAsync(doc, CorrectionScope.Target, schema, new() { ["invoice.note"] = "von Hand" });
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.RenormalizeAsync((await invoices.LoadAsync(doc))!.Doc, schema);
        });

        var after = await LoadAsync(doc);
        Assert.NotEqual(before.Revision!.Id, after.Revision!.Id);
        Assert.Equal(ids, after.Files.Select(f => f.Id));
        await OfferedAsync(ids, []);

        // a value of the invoice changes: the files are those of an earlier state, and new ones are made
        await SetAsync(doc, CorrectionScope.Source, null, new() { ["BT-27"] = "Berichtigt GmbH" });
        var changed = await LoadAsync(doc);
        var current = changed.Files.Where(changed.IsCurrent).ToList();
        Assert.Equal([GeneratedKind.Pdf, GeneratedKind.XRechnungUbl], current.Select(f => f.Kind).OrderBy(k => k.ToString()));
        await OfferedAsync([.. current.Select(f => f.Id)], ids);
        Assert.Contains("Berichtigt GmbH", await program.GetStringAsync($"/api/v1/invoices/{doc}/xrechnung"));

        // the page, the API, the link and the filter of the list say the same
        async Task OfferedAsync(List<long> now, List<long> earlier)
        {
            Assert.Equal(HttpStatusCode.OK, (await program.GetAsync($"/api/v1/invoices/{doc}/xrechnung")).StatusCode);
            using var json = JsonDocument.Parse(await program.GetStringAsync($"/api/v1/invoices/{doc}"));
            Assert.Equal(now.Order(), json.RootElement.GetProperty("files").EnumerateArray().Where(f => f.GetProperty("current").GetBoolean()).Select(f => f.GetProperty("id").GetInt64()).Order());
            using var visitor = app.NewClient();
            var page = await AppFixture.TextAsync(visitor, $"/s/{token}");
            foreach (var (id, isNow) in now.Select(i => (i, true)).Concat(earlier.Select(i => (i, false))))
            {
                Assert.Equal(isNow, page.Contains($"fileId={id}\"", StringComparison.Ordinal));
                Assert.Equal(isNow ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await visitor.GetAsync($"/s/{token}/file/generated?fileId={id}")).StatusCode);
            }

            Assert.True(await app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceMesh.Services.Documents.DocumentListService>().WithXRechnung(sp.GetRequiredService<ImDbContext>().Invoice, true).AnyAsync(i => i.Id == doc)));
        }
    }

    [DatabaseFact]
    public async Task The_page_before_activating_names_the_exports_that_lose_something()
    {
        var schema = await CopyAsync("Export verliert");
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            db.ExportProfile.Add(new ExportProfile { Name = "Zeilen", TargetSchemaId = schema, OptionsJson = CoreJson.Serialize(new ExportOptions { Format = ExportFormat.Csv, CsvLayout = CsvLayout.ItemPerRow, RowGroup = "lines" }) });
            db.ExportProfile.Add(new ExportProfile { Name = "Kopfdaten", TargetSchemaId = schema, OptionsJson = CoreJson.Serialize(new ExportOptions { Groups = ["invoice"] }) });
            await db.SaveChangesAsync();
        });
        using var client = await AdminAsync();

        // another technical name is no loss: the export takes it along
        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.RenameGroup(edit.Schema.Group("lines")!, "positionen")));
        Assert.DoesNotContain("verliert:", await AppFixture.TextAsync(client, $"/Schemas/Activate?id={schema}"));

        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.Schema.Groups.RemoveAll(g => g.Key == "positionen")));
        var page = await AppFixture.TextAsync(client, $"/Schemas/Activate?id={schema}");
        Assert.Contains("Der Export „Zeilen“ verliert:", page);
        Assert.DoesNotContain("Der Export „Kopfdaten“", page);
    }

    [DatabaseFact]
    public async Task A_draft_that_was_never_active_cannot_be_thrown_away()
    {
        var schema = await CopyAsync("Nie aktiv", activate: false);
        await Assert.ThrowsAsync<DefinitionException>(() => EditorAsync(e => e.DiscardAsync(schema)));
        Assert.NotNull((await EditorAsync(e => e.WorkAsync(schema)))!.Draft);

        await EditorAsync(e => e.ActivateAsync(schema, null));
        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.Schema.Group("invoice")!.Fields.RemoveAt(0)));
        Assert.True((await EditorAsync(e => e.WorkAsync(schema)))!.HasDraft);
        await EditorAsync(e => e.DiscardAsync(schema));
        var work = (await EditorAsync(e => e.WorkAsync(schema)))!;
        Assert.False(work.HasDraft);
        Assert.NotNull(work.Definition.Find("invoice.number"));
    }

    [DatabaseFact]
    public async Task A_copy_has_what_is_seen_the_draft_and_all_its_sources()
    {
        var schema = await CopyAsync("Vorlage");
        await EditorAsync(e => e.AddVariantAsync(schema, new VariantInput("Nur CII", null, "ZUGFeRD", null, null, 0, true)));
        await EditorAsync(e => e.EditAsync(schema, null, edit =>
        {
            edit.Schema.Group("invoice")!.Fields.Add(new SchemaField { Key = "project", Label = "Projekt" });
            edit.Mapping.SetRules("invoice.project", [new MappingRule { Target = "invoice.project", Sources = ["bt:BT-11"] }]);
        }));

        var copy = await EditorAsync(async e => (await e.CopyAsync(schema, "Abzug")).Id);
        var work = (await EditorAsync(e => e.WorkAsync(copy)))!;
        Assert.NotNull(work.Definition.Find("invoice.project"));
        Assert.Equal(["bt:BT-11"], work.Mapping.Definition.RulesFor("invoice.project").Single().Sources);
        Assert.Equal(["Nur CII"], work.Mappings.Skip(1).Select(m => m.Set.Name));
        Assert.Null(work.Active);
        Assert.False(work.Schema.IsDefault);
    }

    [DatabaseFact]
    public async Task An_earlier_state_comes_back_as_a_draft()
    {
        var schema = await CopyAsync("Zurück");
        var doc = await DocumentAsync("Zurueck", schema);
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.CorrectAsync((await invoices.LoadAsync(doc))!.Doc, CorrectionScope.Target, new Dictionary<string, string?> { ["invoice.note"] = "von Hand" }, null, schema);
        });
        await EditorAsync(e => e.EditAsync(schema, null, edit =>
        {
            edit.RenameField(edit.Schema.Group("invoice")!, edit.Schema.Find("invoice.note")!.Value.Field, "comment");
            edit.Mapping.SetRules("invoice.number", [new MappingRule { Target = "invoice.number", Sources = ["bt:BT-13"] }]);
        }));
        await EditorAsync(e => e.ActivateAsync(schema, "Umbau"));

        var states = await EditorAsync(e => e.StatesAsync(schema));
        Assert.Equal(2, states.Count);
        Assert.True(states[0].IsCurrent);
        Assert.Equal("Umbau", states[0].Note);
        Assert.Contains(states[0].Changes, c => c.Text.Contains("kommt jetzt aus: Bestellnummer", StringComparison.Ordinal));

        Assert.True(await EditorAsync(e => e.RestoreAsync(schema, states[1].Date)));
        var work = (await EditorAsync(e => e.WorkAsync(schema)))!;
        Assert.True(work.HasDraft);
        Assert.NotNull(work.Definition.Find("invoice.note"));
        Assert.Equal(["bt:BT-1"], work.Mapping.Definition.RulesFor("invoice.number").Single().Sources);

        // the name goes back too, and the correction with it
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);
        Assert.Equal("von Hand", await ValueAsync(doc, "invoice.note"));
        Assert.Equal("RE-Zurueck", await ValueAsync(doc, "invoice.number"));
        Assert.Equal(3, (await EditorAsync(e => e.StatesAsync(schema))).Count);
    }

    [DatabaseFact]
    public async Task New_documents_never_get_fields_that_are_not_active()
    {
        var schema = await CopyAsync("Nicht aktiv", activate: false);
        await Assert.ThrowsAsync<DefinitionException>(() => EditorAsync(e => e.MakeDefaultAsync(schema)));
        var standard = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<DefinitionService>().DefaultSchemaAsync()).Id);
        Assert.NotEqual(schema, standard);
    }

    /// <summary>Who puts new fields in force is asked right there whether new documents get them: otherwise nothing seems to happen.</summary>
    [DatabaseFact]
    public async Task Activating_fields_offers_them_to_new_documents()
    {
        using var client = await AdminAsync();
        var before = await app.WithScopeAsync(sp => sp.GetRequiredService<DefinitionService>().DefaultSchemaAsync());
        var schema = await CopyAsync("Fürs Neue", activate: false);
        try
        {
            var page = await AppFixture.TextAsync(client, $"/Schemas/Activate?id={schema}");
            Assert.Contains("Neue Belege bekommen diese Felder", page);
            Assert.Contains($"Bisher bekommen sie „{before.Name}“.", page);
            Assert.Matches("name=\"forNew\"[^>]*checked", page);

            await AppFixture.PostFormAsync(client, $"/Schemas/Activate?id={schema}", new Dictionary<string, string>());
            Assert.Contains($"Aktiv. Neue Belege bekommen weiter „{before.Name}“.", await AppFixture.TextAsync(client, $"/Schemas/Edit?id={schema}"));
            Assert.Equal(before.Id, (await app.WithScopeAsync(sp => sp.GetRequiredService<DefinitionService>().DefaultSchemaAsync())).Id);

            // With a later version the switch is there too, and off: the person decided before.
            await EditorAsync(e => e.EditAsync(schema, null, edit => edit.Schema.Group("totals")!.Label = "Endbeträge"));
            Assert.DoesNotMatch("name=\"forNew\"[^>]*checked", await AppFixture.TextAsync(client, $"/Schemas/Activate?id={schema}"));
            await AppFixture.PostFormAsync(client, $"/Schemas/Activate?id={schema}", new Dictionary<string, string> { ["forNew"] = "true" });
            Assert.Equal(schema, (await app.WithScopeAsync(sp => sp.GetRequiredService<DefinitionService>().DefaultSchemaAsync())).Id);
            Assert.Contains("Aktiv. Neue Belege bekommen ab jetzt diese Felder.", await AppFixture.TextAsync(client, $"/Schemas/Edit?id={schema}"));

            // The list new documents get cannot be deleted, so nothing offers it; the page says what to do first.
            var settings = await AppFixture.TextAsync(client, $"/Schemas/Settings?id={schema}");
            Assert.DoesNotContain("handler=Delete", settings);
            Assert.DoesNotContain("mat-btn--danger", settings);
            Assert.Contains("eine andere Feldliste für neue Belege", settings);
            Assert.Contains("handler=Delete", await AppFixture.TextAsync(client, $"/Schemas/Settings?id={before.Id}"));
        }
        finally
        {
            await EditorAsync(e => e.MakeDefaultAsync(before.Id));
        }
    }

    /// <summary>What InvoiceMesh knows about a file is a code in the data and the exports; the pages say it in words.</summary>
    [DatabaseFact]
    public async Task The_facts_about_a_file_are_shown_in_words()
    {
        using var client = await AdminAsync();
        var schema = await CopyAsync("In Worten");
        var doc = await DocumentAsync("InWorten", schema);
        var page = await AppFixture.TextAsync(client, $"/Schemas/Edit?id={schema}&beispiel={doc}");
        Assert.Contains("im-fields__value \">UBL<", page);
        Assert.Contains("im-fields__value \">XML<", page);
        Assert.DoesNotContain(">Ubl<", page);
        Assert.Equal("Ubl", InvoiceService.FieldText((await LoadAsync(doc)).Data, "source.syntax"));
    }

    [DatabaseFact]
    public async Task The_sources_for_every_format_cannot_be_deleted_or_made_special()
    {
        var schema = await CopyAsync("Für alle");
        var work = (await EditorAsync(e => e.WorkAsync(schema)))!;
        await Assert.ThrowsAsync<DefinitionException>(() => EditorAsync(e => e.DeleteVariantAsync(work.Mapping.Set.Id)));
        await Assert.ThrowsAsync<DefinitionException>(() => EditorAsync(e => e.ChangeVariantAsync(work.Mapping.Set.Id, new VariantInput("Nur UBL", "Ubl", null, null, null, 0, true))));
    }

    [DatabaseFact]
    public async Task A_document_that_failed_for_want_of_sources_recovers()
    {
        var schema = await CopyAsync("Erholt sich");
        var doc = await DocumentAsync("Erholt", schema);
        await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.Where(i => i.Id == doc).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.ProcessingStatus, ProcessingStatus.Failed).SetProperty(i => i.ProcessingError, "Kein passendes Mapping.").SetProperty(i => i.SchemaVersionId, (long?)null).SetProperty(i => i.MappingVersionId, (long?)null)));
        app.Services.GetRequiredService<DefinitionUpdates>().Signal();

        var deadline = DateTime.UtcNow.AddSeconds(60);
        InvoiceContext ctx;
        while ((ctx = await LoadAsync(doc)).Doc.ProcessingStatus == ProcessingStatus.Failed)
        {
            Assert.True(DateTime.UtcNow < deadline, "The document did not recover.");
            await Task.Delay(200);
        }

        Assert.Null(ctx.Doc.ProcessingError);
        Assert.Equal("RE-Erholt", InvoiceService.FieldText(ctx.Data, "invoice.number"));
    }

    [DatabaseFact]
    public async Task The_json_has_the_order_of_the_fields()
    {
        var schema = await CopyAsync("Reihenfolge");
        var doc = await DocumentAsync("Reihenfolge", schema);
        await EditorAsync(e => e.EditAsync(schema, null, edit =>
        {
            edit.Schema.Group("invoice")!.Fields.Reverse();
            edit.Schema.Groups.Reverse();
        }));
        await EditorAsync(e => e.ActivateAsync(schema, null));
        await UpToDateAsync(schema);

        var definition = (await EditorAsync(e => e.WorkAsync(schema)))!.Definition;
        using var client = await AdminAsync();
        using var json = JsonDocument.Parse(await client.GetStringAsync($"/files/{doc}/normalized.json"));
        var data = json.RootElement.TryGetProperty("invoice", out _) ? json.RootElement : json.RootElement.GetProperty("data");
        string[] Known(IEnumerable<string> keys, IEnumerable<string> wanted) => [.. keys.Where(k => wanted.Contains(k))];
        var groups = definition.Groups.Select(g => g.Key).ToList();
        var there = Known(data.EnumerateObject().Select(p => p.Name), groups);
        Assert.Equal(groups.Where(there.Contains), there);
        var fields = definition.Group("invoice")!.Fields.Select(f => f.Key).ToList();
        var inside = Known(data.GetProperty("invoice").EnumerateObject().Select(p => p.Name), fields);
        Assert.Equal(fields.Where(inside.Contains), inside);
        Assert.True(inside.Length > 3);
    }

    // ------------------------------------------------------------------------------------------------ the pages

    [DatabaseFact]
    public async Task Many_fields_are_added_with_ticks()
    {
        var schema = await CopyAsync("Haken");
        using var client = await AdminAsync();
        var page = await AppFixture.TextAsync(client, $"/Schemas/Add?id={schema}");
        Assert.Contains("Spezifikationskennung", page);

        var token = await AppFixture.TokenAsync(client, $"/Schemas/Add?id={schema}");
        var response = await client.PostAsync($"/Schemas/Add?id={schema}", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("pick", "bt:BT-24"), new("pick", "bt:BT-136")]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var work = (await EditorAsync(e => e.WorkAsync(schema)))!;
        Assert.Contains(work.Mapping.Definition.Rules, r => r.Sources.Contains("bt:BT-24"));
        var inner = work.Definition.Groups.Single(g => g.Parent == "lines");
        Assert.Contains(work.Mapping.Definition.Rules, r => r.Sources.Contains("bt:BT-136") && r.Target.StartsWith(inner.Key + ".", StringComparison.Ordinal));
        Assert.Empty(work.Definition.Problems());
    }

    [DatabaseFact]
    public async Task A_field_is_made_with_its_source_in_one_step_and_trying_stores_nothing()
    {
        var schema = await CopyAsync("Ein Feld");
        var doc = await DocumentAsync("EinFeld", schema);
        using var client = await AdminAsync();
        var url = $"/Schemas/Field?id={schema}&group=invoice&beispiel={doc}";
        var form = new Dictionary<string, string>
        {
            ["Input.Label"] = "Unser Zeichen", ["Input.Type"] = "Text", ["Input.Group"] = "invoice", ["Rule.Sources[0]"] = "bt:BT-1", ["Rule.Combine"] = "First", ["Rule.Steps[0].Op"] = "prefix", ["Rule.Steps[0].Arg"] = "X-",
        };

        var tried = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(form) { ["schritt"] = "wert" }));
        Assert.Contains("X-RE-EinFeld", tried);
        Assert.False((await EditorAsync(e => e.WorkAsync(schema)))!.HasDraft);

        var saved = await AppFixture.PostFormAsync(client, url, form);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.EndsWith("#f-invoice-unserZeichen", saved.Headers.Location!.OriginalString);
        var work = (await EditorAsync(e => e.WorkAsync(schema)))!;
        Assert.Equal("Unser Zeichen", work.Definition.Find("invoice.unserZeichen")!.Value.Field.Label);
        Assert.Equal("prefix", work.Mapping.Definition.RulesFor("invoice.unserZeichen").Single().Transforms.Single().Op);

        // the draft is seen on a real document, but the document has what is in force
        var test = await AppFixture.TextAsync(client, $"/Schemas/Test?id={schema}&beispiel={doc}");
        Assert.Contains("X-RE-EinFeld", test);
        Assert.Null(await ValueAsync(doc, "invoice.unserZeichen"));

        // what activating would do, then doing it
        var activate = await AppFixture.TextAsync(client, $"/Schemas/Activate?id={schema}");
        Assert.Contains("neues Feld „Unser Zeichen“", activate);
        Assert.Contains("Ein Beleg bekommt andere Werte", activate.Replace("1 Beleg", "Ein Beleg", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Redirect, (await AppFixture.PostFormAsync(client, $"/Schemas/Activate?id={schema}", new Dictionary<string, string> { ["note"] = "Zeichen" })).StatusCode);
        await UpToDateAsync(schema);
        Assert.Equal("X-RE-EinFeld", await ValueAsync(doc, "invoice.unserZeichen"));
    }

    [DatabaseFact]
    public async Task A_field_without_a_name_or_with_a_taken_one_is_not_stored()
    {
        var schema = await CopyAsync("Prüfen");
        using var client = await AdminAsync();
        var none = await AppFixture.PostFormAsync(client, $"/Schemas/Field?id={schema}&group=invoice", new Dictionary<string, string> { ["Input.Label"] = " ", ["Input.Type"] = "Text" });
        Assert.Contains("Bitte gib dem Feld einen Namen.", await AppFixture.TextAsync(none));
        var taken = await AppFixture.PostFormAsync(client, $"/Schemas/Field?id={schema}&group=invoice", new Dictionary<string, string> { ["Input.Label"] = "Doppelt", ["Input.Type"] = "Text", ["Input.Key"] = "number" });
        Assert.Contains("Diesen Namen hat schon ein anderes Feld der Gruppe.", await AppFixture.TextAsync(taken));
        Assert.False((await EditorAsync(e => e.WorkAsync(schema)))!.HasDraft);
    }

    /// <summary>Without the script the source chosen last travels with "Speichern". A page that comes back with an error has it in the list, and no longer in the field it was chosen in.</summary>
    [DatabaseFact]
    public async Task A_source_chosen_last_is_not_added_again_when_the_page_comes_back_with_an_error()
    {
        var schema = await CopyAsync("Noch einmal");
        using var client = await AdminAsync();
        foreach (var url in new[] { $"/Schemas/Field?id={schema}&group=invoice", $"/Schemas/Case?id={schema}&group=invoice&field=note" })
        {
            var back = await AppFixture.PostFormAsync(client, url, new Dictionary<string, string> { ["Input.Label"] = " ", ["Input.Type"] = "Text", ["Rule.NewSource"] = "bt:BT-83", ["Rule.NewStep"] = "upper" });
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
            var page = await AppFixture.TextAsync(back);
            Assert.Matches("name=\"Rule.Sources\" value=\"bt:BT-83\"", page);
            Assert.Matches("name=\"Rule.Steps\\[0\\].Op\" value=\"upper\"", page);
            Assert.DoesNotMatch("<input[^>]*name=\"Rule.New(Source|Step)\"[^>]*value=\"[^\"]", page);
        }
    }

    [DatabaseFact]
    public async Task Sources_for_one_format_change_that_format_only()
    {
        var schema = await CopyAsync("Je Format");
        using var client = await AdminAsync();
        var made = await AppFixture.PostFormAsync(client, $"/Mappings/Variant?schema={schema}", new Dictionary<string, string> { ["Input.Name"] = "Nur Peppol", ["Input.Standard"] = "Peppol BIS Billing", ["Input.IsEnabled"] = "true", ["Input.Priority"] = "0" });
        Assert.Equal(HttpStatusCode.Redirect, made.StatusCode);
        var set = AppFixture.LocationQuery(made, "fuer");

        // the page has no name of the field to fill in here, and does not ask for one
        var saved = await AppFixture.PostFormAsync(client, $"/Schemas/Field?id={schema}&group=invoice&field=note&fuer={set}", new Dictionary<string, string> { ["Rule.Sources[0]"] = "bt:BT-20", ["Rule.Combine"] = "First" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var work = (await EditorAsync(e => e.WorkAsync(schema, long.Parse(set))))!;
        Assert.True(work.IsVariant);
        Assert.Equal(["bt:BT-20"], work.Mapping.Definition.RulesFor("invoice.note").Single().Sources);
        Assert.Equal(["bt:BT-22"], work.Mappings[0].Definition.RulesFor("invoice.note").Single().Sources);

        // a change for every format reaches it where it had the same
        await EditorAsync(e => e.EditAsync(schema, null, edit => edit.Mapping.SetRules("invoice.number", [new MappingRule { Target = "invoice.number", Sources = ["bt:BT-13"] }])));
        work = (await EditorAsync(e => e.WorkAsync(schema, long.Parse(set))))!;
        Assert.Equal(["bt:BT-13"], work.Mapping.Definition.RulesFor("invoice.number").Single().Sources);
        Assert.Equal(["bt:BT-20"], work.Mapping.Definition.RulesFor("invoice.note").Single().Sources);

        // the menu says that a draft waits, and no longer does when the fields are gone
        async Task<int> DraftsAsync() => await app.WithScopeAsync(async sp =>
        {
            var counts = sp.GetRequiredService<NavCounts>();
            counts.Invalidate();
            return (await counts.GetAsync()).MappingDrafts;
        });
        var drafts = await DraftsAsync();
        await EditorAsync(e => e.DeleteAsync(schema));
        Assert.Equal(drafts - 2, await DraftsAsync());
    }

    [DatabaseFact]
    public async Task The_order_of_the_fields_is_stored_and_the_draft_can_be_thrown_away_on_the_page()
    {
        var schema = await CopyAsync("Sortieren");
        using var client = await AdminAsync();
        var keys = (await EditorAsync(e => e.WorkAsync(schema)))!.Definition.Group("invoice")!.Fields.Select(f => f.Key).ToList();
        var token = await AppFixture.TokenAsync(client, $"/Schemas/Edit?id={schema}");
        var body = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token), new("group", "invoice") };
        body.AddRange(keys.AsEnumerable().Reverse().Select(k => new KeyValuePair<string, string>("key", k)));
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/Schemas/Edit?id={schema}&handler=Order", new FormUrlEncodedContent(body))).StatusCode);
        Assert.Equal(keys.AsEnumerable().Reverse(), (await EditorAsync(e => e.WorkAsync(schema)))!.Definition.Group("invoice")!.Fields.Select(f => f.Key));

        // the form on the page carries its own token
        var html = await client.GetStringAsync($"/Schemas/Edit?id={schema}");
        var discard = Regex.Match(html, "<form[^>]*handler=Discard[^>]*>(.*?)</form>", RegexOptions.Singleline);
        Assert.Contains("__RequestVerificationToken", discard.Groups[1].Value);
        Assert.Equal(HttpStatusCode.Redirect, (await AppFixture.PostFormAsync(client, $"/Schemas/Edit?id={schema}", new Dictionary<string, string>(), $"/Schemas/Edit?id={schema}&handler=Discard")).StatusCode);
        Assert.False((await EditorAsync(e => e.WorkAsync(schema)))!.HasDraft);
    }

    [DatabaseFact]
    public async Task A_broken_file_gives_a_message_and_changes_nothing()
    {
        var schema = await CopyAsync("Datei");
        using var client = await AdminAsync();
        var file = await client.GetStringAsync($"/Schemas/Settings?id={schema}&handler=Export");
        Assert.Equal("Datei", SchemaFile.Read(file).Name);

        async Task<string> ImportAsync(string text)
        {
            using var body = new MultipartFormDataContent
            {
                { new StringContent(await AppFixture.TokenAsync(client, $"/Schemas/Settings?id={schema}")), "__RequestVerificationToken" },
                { new StringContent(text), "file", "felder.json" },
            };
            var response = await client.PostAsync($"/Schemas/Settings?id={schema}&handler=Import", body);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return await AppFixture.TextAsync(client, response.Headers.Location!.OriginalString);
        }

        Assert.Contains("Das ist keine Datei mit Feldern von InvoiceMesh.", await ImportAsync(file[..^40]));
        Assert.False((await EditorAsync(e => e.WorkAsync(schema)))!.HasDraft);
        Assert.Contains("sind jetzt dein Entwurf", await ImportAsync(file.Replace("Rechnungsnummer", "Belegnummer", StringComparison.Ordinal)));
        Assert.Equal("Belegnummer", (await EditorAsync(e => e.WorkAsync(schema)))!.Definition.Find("invoice.number")!.Value.Field.Label);
    }

    [DatabaseFact]
    public async Task The_addresses_of_the_replaced_pages_still_lead_somewhere()
    {
        var schema = await CopyAsync("Adressen");
        var set = (await EditorAsync(e => e.WorkAsync(schema)))!.Mapping.Set.Id;
        using var client = await AdminAsync();
        foreach (var (old, path) in new[]
                 {
                     ("/Schemas/Edit", "/Schemas/New"), ("/Mappings/Edit", "/Mappings"), ($"/Mappings/Edit?id={set}", "/Schemas/Edit"), ($"/Mappings/Test?id={set}", "/Schemas/Test"),
                     ($"/Mappings/Versions?id={set}", "/Schemas/Versions"), ($"/Mappings/Rule?id={set}&target=invoice.number", "/Schemas/Field"), ("/Admin/Formats", "/Formats"),
                 })
        {
            var response = await client.GetAsync(old);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{old} answered {(int)response.StatusCode}");
            Assert.Equal(path, AppFixture.LocationPath(response));
            if (old.Contains("id=", StringComparison.Ordinal))
            {
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(response.Headers.Location)).StatusCode);
            }
        }

        // from the data of a document to its fields
        var doc = await DocumentAsync("Adressen", schema);
        Assert.Contains($"/Mappings/Edit?id={set}", await client.GetStringAsync($"/Invoices/Data?id={doc}"));
    }

    [DatabaseFact]
    public async Task An_own_format_stands_in_the_list_and_its_identifier_only_once()
    {
        using var client = await AdminAsync();
        var format = new Dictionary<string, string> { ["Input.Standard"] = "Probeformat", ["Input.Profile"] = "Basis", ["Input.Version"] = "1.0", ["Input.Identifier"] = "urn:example.org:probe", ["Input.En16931"] = "true" };
        Assert.Equal("/Formats", AppFixture.LocationPath(await AppFixture.PostFormAsync(client, "/Admin/Formats/Edit", format)));
        Assert.Contains("Diese Kennung hat schon ein eigenes Format.", await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, "/Admin/Formats/Edit", format)));
        var list = await AppFixture.TextAsync(client, "/Formats");
        Assert.Contains("Probeformat", list);
        Assert.Contains("/Admin/Formats/Edit?id=urn%3Aexample.org%3Aprobe", list);
        app.Services.GetRequiredService<ConfigStore>().Update(c => c.Formats.Custom.Clear());
    }

    /// <summary>Two pages of the same format, in one of them it is deleted: the other one must not hit the next format.</summary>
    [DatabaseFact]
    public async Task An_own_format_that_is_gone_takes_no_other_one_with_it()
    {
        using var client = await AdminAsync();
        Dictionary<string, string> Format(string name) => new() { ["Input.Standard"] = name, ["Input.Profile"] = "P", ["Input.Version"] = "1", ["Input.Identifier"] = "urn:example.org:" + name.ToLowerInvariant(), ["Input.En16931"] = "true" };
        foreach (var name in new[] { "Alpha", "Beta", "Gamma" })
        {
            await AppFixture.PostFormAsync(client, "/Admin/Formats/Edit", Format(name));
        }

        const string alpha = "/Admin/Formats/Edit?id=urn%3Aexample.org%3Aalpha";
        const string beta = "/Admin/Formats/Edit?id=urn%3Aexample.org%3Abeta";
        Assert.Equal("/Formats", AppFixture.LocationPath(await AppFixture.PostFormAsync(client, alpha, new Dictionary<string, string>(), alpha + "&handler=Delete")));
        Assert.Equal(HttpStatusCode.NotFound, (await AppFixture.PostFormAsync(client, beta, new Dictionary<string, string>(), alpha + "&handler=Delete")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AppFixture.PostFormAsync(client, beta, Format("Alpha"), alpha)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(alpha)).StatusCode);
        var config = app.Services.GetRequiredService<ConfigStore>();
        Assert.Equal(["Beta", "Gamma"], config.Current.Formats.Custom.Select(f => f.Standard));
        Assert.Contains("Alpha · P (urn:example.org:alpha)", await AppFixture.TextAsync(client, "/Admin/Activity"));
        config.Update(c => c.Formats.Custom.Clear());
    }

    /// <summary>The column "Belege" counts every document whose format was recognised, and each once: also a ZUGFeRD PDF with the plain identifier of EN 16931.</summary>
    [DatabaseFact]
    public async Task The_documents_of_the_formats_add_up()
    {
        using var client = await AdminAsync();
        var schema = await CopyAsync("Zählen");
        await DocumentAsync("Zaehlen", schema);
        await app.WithScopeAsync(async sp =>
        {
            var pdf = Core.TestPdf.Hybrid(Core.Samples.Bytes("facturx-en16931.xml"), Core.TestPdf.Invoice);
            await app.ProcessedAsync((await sp.GetRequiredService<InvoiceService>().AddAsync(pdf, "zaehlen.pdf")).Document.Id);
        });

        var rows = Regex.Matches(await AppFixture.TextAsync(client, "/Formats"), "<tr>\\s*<td data-label=\"Format\".*?</tr>", RegexOptions.Singleline).Select(m => m.Value).Where(r => r.Contains("data-label=\"Belege\"", StringComparison.Ordinal)).ToList();
        int Count(string row) => int.Parse(Regex.Match(row, "data-label=\"Belege\"[^>]*>\\s*([0-9.]+)").Groups[1].Value);
        var known = await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.CountAsync(i => i.Standard != null && i.Standard != "Unbekannt"));
        Assert.Equal(known, rows.Sum(Count));
        var hybrid = rows.Single(r => r.Contains("ZUGFeRD / Factur-X", StringComparison.Ordinal));
        Assert.True(Count(hybrid) >= 1);
        Assert.Contains("EN 16931 (Comfort), Extended", hybrid);
    }
}
