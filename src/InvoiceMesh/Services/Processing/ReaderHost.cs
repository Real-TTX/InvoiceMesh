using System.Collections.Concurrent;
using System.Diagnostics;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Imaging;

namespace InvoiceMesh.Services.Processing;

/// <summary>A job for the reader process, written as <c>request.json</c> into a folder of its own, with the file beside it as <c>in</c>. Either <see cref="Read"/> or <see cref="Draw"/>.</summary>
public sealed record ReaderRequest(FileKind Kind, ReadJob? Read = null, DrawJob? Draw = null);

/// <summary>Read the file. The specifications the administrator added and the languages come along: the reader process knows neither the database nor the configuration.</summary>
public sealed record ReadJob(string FileName, bool Recognize, string Languages, IReadOnlyList<Specification> Specifications);

/// <summary>Draw the pages for the screen, as <c>page-1.png</c> or <c>page-1.jpg</c>, turned the way the text recognition turned them.</summary>
public sealed record DrawJob(int FirstPages, int LastPages, int LongSide, IReadOnlyList<PageCorrection> Corrections);

/// <summary>A page that was drawn: its number, its file and its size in pixels.</summary>
public sealed record DrawnPage(int Number, string File, int Width, int Height);

/// <summary>The answer, written as <c>result.json</c>. <see cref="Error"/> is a sentence for a person when nothing could be done.</summary>
public sealed record ReaderResult(ExtractionResult? Read = null, IReadOnlyList<DrawnPage>? Drawn = null, int PageCount = 0, string? Error = null, string? Detail = null);

/// <summary>
/// The process that takes files apart (<c>dotnet InvoiceMesh.dll --reader</c>). PDFs and pictures come from anywhere, and the libraries that read them can fill the stack or the memory:
/// that ends a process and cannot be caught. So it is not the one that serves the pages. It gets the path of a folder per line on its standard input, does the job in there, and answers with
/// a line; it ends when its input is closed. It has a limit for its memory, the lowest priority, and is the first the system ends when memory runs short.
/// </summary>
public static class ReaderHost
{
    public const string Argument = "--reader";

    public const string Request = "request.json";

    public const string Result = "result.json";

    public const string Input = "in";

    public static async Task<int> RunAsync()
    {
        StepBack();
        var answers = Console.Out;
        Console.SetOut(TextWriter.Null); // nothing but the answers may be written there
        while (await Console.In.ReadLineAsync() is { Length: > 0 } folder)
        {
            ReaderResult result;
            try
            {
                var request = CoreJson.Deserialize<ReaderRequest>(await File.ReadAllTextAsync(Path.Combine(folder, Request)));
                result = await HandleAsync(request, folder);
            }
            catch (UnreadableFileException ex)
            {
                result = new ReaderResult(Error: ex.Message, Detail: ex.Detail);
            }
            catch (TimeoutException ex)
            {
                result = new ReaderResult(Error: "Das Lesen der Datei hat zu lange gedauert.", Detail: ex.Message);
            }

            // Anything else, first of all a lack of memory, ends the process: the application takes a new one and tries once more.
            await File.WriteAllTextAsync(Path.Combine(folder, Result), CoreJson.Serialize(result));
            await answers.WriteLineAsync("done");
            await answers.FlushAsync();
        }

        return 0;
    }

    public static async Task<ReaderResult> HandleAsync(ReaderRequest request, string folder)
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(folder, Input));
        if (request.Read is { } read)
        {
            var reader = new InvoiceReader(new SpecificationRegistry(read.Specifications), new TesseractOcr(() => read.Languages));
            return new ReaderResult(Read: await reader.ReadAsync(bytes, read.FileName, default, read.Recognize));
        }

        return await DrawAsync(bytes, request.Kind, request.Draw ?? throw new InvalidOperationException("A request without a job."), folder);
    }

    // ------------------------------------------------------------------------------------------------------------ pages for the screen

    /// <summary>The first pages of a long document come in one or two seconds instead of five, and a person waits for them.</summary>
    private const int PagesAtOnce = 3;

    private static async Task<ReaderResult> DrawAsync(byte[] bytes, FileKind kind, DrawJob job, string folder)
    {
        int count, atOnce;
        Func<int, Task<Raster>> draw;
        if (kind == FileKind.Pdf)
        {
            var pdf = await Poppler.OpenAsync(Path.Combine(folder, Input), default);
            count = pdf.PageCount;
            atOnce = Math.Clamp(Environment.ProcessorCount, 1, PagesAtOnce);
            draw = async page => (await pdf.DrawAsync(page, job.LongSide, null, color: true, default)).Page;
        }
        else
        {
            var images = PictureFile.Pages(bytes);
            count = images.Count;
            atOnce = 1; // a scan is unpacked whole before it is made smaller: two of them would need twice the memory
            draw = page => Task.FromResult(PictureFile.Read(bytes, images[page - 1], job.LongSide, color: true));
        }

        var corrections = job.Corrections.ToDictionary(c => c.Page);
        var drawn = new ConcurrentBag<DrawnPage>();
        Exception? failure = null;
        await Parallel.ForEachAsync(PageChoice.Of(count, job.FirstPages, job.LastPages), new ParallelOptions { MaxDegreeOfParallelism = atOnce }, async (page, _) =>
        {
            try
            {
                var raster = await draw(page);
                if (corrections.TryGetValue(page, out var correction))
                {
                    raster = raster.Straighten(correction.Turn, correction.Tilt);
                }

                var (image, extension) = PictureFile.Encode(raster);
                var file = $"page-{page}.{extension}";
                await File.WriteAllBytesAsync(Path.Combine(folder, file), image);
                drawn.Add(new DrawnPage(page, file, raster.Width, raster.Height));
            }
            catch (Exception ex) when (ex is UnreadableFileException or TimeoutException or InvalidDataException)
            {
                failure ??= ex; // the other pages are still worth showing
            }
        });

        return drawn.IsEmpty && failure is not null
            ? new ReaderResult(Error: "Die Seiten lassen sich nicht zeichnen.", Detail: failure.Message)
            : new ReaderResult(Drawn: [.. drawn.OrderBy(p => p.Number)], PageCount: count);
    }

    // ------------------------------------------------------------------------------------------------------------ manners

    /// <summary>The pages of the application come first: this process gets what is left of the processor, and gives way when memory is short.</summary>
    private static void StepBack()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = ProcessPriorityClass.BelowNormal;
            if (OperatingSystem.IsLinux())
            {
                File.WriteAllText("/proc/self/oom_score_adj", "700");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Not allowed here: it works without.
        }
    }
}
