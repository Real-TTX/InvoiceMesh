using System.Text;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>A file that comes in twice: the second document is to be looked at until a person confirms it or deletes it.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class DoublesTests(AppFixture app) : IClassFixture<AppFixture>
{
    private static byte[] File(string number)
        => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Core.Samples.Bytes("xrechnung-ubl.xml")).Replace("RE-2026-0815", number, StringComparison.Ordinal));

    private async Task<InvoiceDocument> AddAsync(string number, string fileName)
    {
        var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(File(number), fileName)).Document.Id);
        return (await app.ProcessedAsync(id)).Document;
    }

    private Task<InvoiceDocument> DocAsync(long id) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.IgnoreQueryFilters().AsNoTracking().FirstAsync(i => i.Id == id));

    private Task<bool> IsInAsync(string view, long id) => app.WithScopeAsync(sp => sp.GetRequiredService<DocumentListService>().Documents(view).AnyAsync(i => i.Id == id));

    private Task DoAsync(long id, Func<InvoiceService, InvoiceDocument, Task> action) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        await action(invoices, (await invoices.LoadAsync(id))!.Doc);
    });

    [DatabaseFact]
    public async Task The_second_document_of_a_file_waits_for_a_person_and_a_third_belongs_to_the_first()
    {
        await app.EnsureAdminAsync();
        var first = await AddAsync("DOPPELT-1", "doppelt-1a.xml");
        var second = await AddAsync("DOPPELT-1", "doppelt-1b.xml");
        var third = await AddAsync("DOPPELT-1", "doppelt-1c.xml");

        Assert.Equal((null, first.Id, first.Id), (first.DuplicateOfId, second.DuplicateOfId, third.DuplicateOfId));
        Assert.True(await IsInAsync("done", first.Id));
        Assert.True(await IsInAsync("review", second.Id));
        Assert.True(await IsInAsync("todo", second.Id));
        Assert.False(await IsInAsync("done", second.Id));

        await DoAsync(second.Id, (s, d) => s.MarkReviewedAsync(d));
        Assert.True(await IsInAsync("done", second.Id));
    }

    [DatabaseFact]
    public async Task When_the_first_one_is_deleted_the_other_is_no_double_and_the_one_that_comes_back_is()
    {
        await app.EnsureAdminAsync();
        var first = await AddAsync("DOPPELT-2", "doppelt-2a.xml");
        var second = await AddAsync("DOPPELT-2", "doppelt-2b.xml");
        await DoAsync(first.Id, (s, d) => s.MarkReviewedAsync(d));
        await DoAsync(first.Id, (s, d) => s.DeleteAsync(d));
        Assert.Null((await DocAsync(second.Id)).DuplicateOfId);
        Assert.True(await IsInAsync("done", second.Id));

        Assert.NotNull(await app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().RestoreAsync(first.Id)));
        var back = await DocAsync(first.Id);
        Assert.Equal((UpdateState.Updated, second.Id, null), (back.UpdateState, back.DuplicateOfId, back.ReviewedDate));
        Assert.True(await IsInAsync("review", first.Id));
        Assert.Null(await app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().RestoreAsync(first.Id)));
    }

    [DatabaseFact]
    public async Task An_open_double_is_in_no_export_until_a_person_decides()
    {
        await app.EnsureAdminAsync();
        await app.WaitForQueueAsync();
        var first = await AddAsync("DOPPELT-3", "doppelt-3a.xml");
        var second = await AddAsync("DOPPELT-3", "doppelt-3b.xml");
        Task<List<long>> SelectAsync(ExportChoice choice, DateTime? last = null) => app.WithScopeAsync(async sp =>
        {
            var exports = sp.GetRequiredService<ExportService>();
            return (await exports.SelectAsync(choice, new ExportProfile { Name = "Probe", LastExportDate = last })).Where(i => i == first.Id || i == second.Id).ToList();
        });

        Assert.Equal([first.Id], await SelectAsync(new ExportChoice(ExportScope.All, [])));
        Assert.Equal([first.Id], await SelectAsync(new ExportChoice(ExportScope.New, []), DateTime.UtcNow.AddHours(-1)));
        Assert.Equal([second.Id], await SelectAsync(new ExportChoice(ExportScope.Selected, [second.Id]))); // ticked by hand
        var exported = DateTime.UtcNow;

        using var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        Assert.Contains("nicht dabei, bis du entscheidest", await AppFixture.TextAsync(client, "/Exports?scope=All"), StringComparison.Ordinal);
        var list = await AppFixture.TextAsync(client, "/Invoices?doppelt=ja");
        Assert.Contains($"/Invoices/Details?id={second.Id}\"", list, StringComparison.Ordinal);
        Assert.DoesNotContain($"/Invoices/Details?id={first.Id}\"", list, StringComparison.Ordinal);
        Assert.Contains("Diese Datei gibt es schon", await AppFixture.TextAsync(client, $"/Invoices/Details?id={second.Id}"), StringComparison.Ordinal);

        // confirmed: it counts, and an export that asks for what is new brings it although it was read before the last one
        await DoAsync(second.Id, (s, d) => s.MarkReviewedAsync(d));
        Assert.Contains(second.Id, await SelectAsync(new ExportChoice(ExportScope.All, [])));
        Assert.Equal([second.Id], await SelectAsync(new ExportChoice(ExportScope.New, []), exported));
    }
}
