using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// Reads documents for the application. XML is read right here, within the limits of <see cref="Core.Xml.XmlNames.Load"/>. PDFs and pictures go to a process of their own
/// (<see cref="ReaderHost"/>): whatever is in the file, the worst that can happen is that this process ends, and then the document says so. It stays for the next file for a while, because
/// starting it takes about half a second.
/// </summary>
public sealed class DocumentReader(ConfigStore config, SpecificationProvider specs, ILogger<DocumentReader> logger) : IDisposable
{
    /// <summary>
    /// Reading the text of a PDF takes a second. What takes longer than this waits with the scans, where it gets its full time, and no longer holds up the others: this is how long a single file can
    /// keep everybody waiting.
    /// </summary>
    internal TimeSpan QuickLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The text recognition keeps to its own limit; this one is for what does not end by itself.</summary>
    internal TimeSpan FullLimit { get; init; } = TesseractOcr.DocumentLimit + TimeSpan.FromMinutes(3);

    private static readonly TimeSpan DrawLimit = TimeSpan.FromMinutes(2);

    /// <summary>An idle process costs memory: it goes after this time.</summary>
    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(30);

    /// <summary>A process that grew beyond this over a large document is not kept.</summary>
    private const long KeepBelowBytes = 260L * 1024 * 1024;

    private readonly ConcurrentStack<ReaderProcess> _idle = new();
    private volatile bool _disposed;
    private int _jobs;

    /// <summary>How many files were given to a reader process so far.</summary>
    internal int Jobs => _jobs;

    /// <summary>Reads a file. It never throws for what is in the file: the result says it, in words.</summary>
    /// <param name="recognize">With false a file that needs the text recognition (or takes long) is only reported as such.</param>
    public async Task<ExtractionResult> ReadAsync(byte[] bytes, string fileName, bool recognize = true, CancellationToken ct = default)
    {
        var kind = InvoiceReader.Sniff(bytes, out var mediaType, out var imageFormat);
        if (kind is not (FileKind.Pdf or FileKind.Image))
        {
            return await new InvoiceReader(specs.Registry).ReadAsync(bytes, fileName, ct);
        }

        var format = new DetectedFormat { Kind = kind, MediaType = mediaType, ImageFormat = imageFormat };
        ExtractionResult Failed(string text, string? detail) => new() { Format = format, Method = ExtractionMethod.None, Messages = [new ExtractionMessage(MessageSeverity.Error, "FILE-UNREADABLE", text, detail)] };
        if (kind == FileKind.Image && !recognize)
        {
            return new ExtractionResult { Format = format, Method = ExtractionMethod.None, NeedsRecognition = true };
        }

        var request = new ReaderRequest(kind, Read: new ReadJob(fileName, recognize, config.Current.Processing.OcrLanguages, specs.Custom));
        try
        {
            using var folder = new TempFolder("im-read-");
            var result = await RunAsync(folder, request, bytes, recognize ? FullLimit : QuickLimit, ct);
            return result.Read ?? Failed(result.Error ?? "Die Datei konnte nicht gelesen werden.", result.Detail);
        }
        catch (TimeoutException ex)
        {
            return recognize
                ? Failed("Das Lesen der Datei hat zu lange gedauert. Teile sie in kleinere Dateien und lade diese hoch.", ex.Message)
                : new ExtractionResult { Format = format, Method = ExtractionMethod.None, NeedsRecognition = true };
        }
        catch (ReaderEndedException ex)
        {
            return Failed("Diese Datei lässt sich nicht lesen: Sie ist beschädigt oder braucht zu viel Speicher. Speichere sie neu, zum Beispiel über „Als PDF drucken“, und lade sie noch einmal hoch.", ex.Message);
        }
    }

    /// <summary>Draws the pages of a PDF or a picture into the folder. Null when they cannot be drawn (the reason goes to the log).</summary>
    public async Task<(IReadOnlyList<DrawnPage> Pages, int PageCount)?> DrawAsync(TempFolder folder, byte[] bytes, DrawJob job, CancellationToken ct = default)
    {
        var kind = InvoiceReader.Sniff(bytes, out _, out _);
        try
        {
            var result = await RunAsync(folder, new ReaderRequest(kind, Draw: job), bytes, DrawLimit, ct);
            if (result.Drawn is { Count: > 0 } drawn)
            {
                return (drawn, result.PageCount);
            }

            logger.LogWarning("The pages could not be drawn: {Error} {Detail}", result.Error, result.Detail);
        }
        catch (Exception ex) when (ex is TimeoutException or ReaderEndedException)
        {
            logger.LogWarning("The pages could not be drawn: {Message}", ex.Message);
        }

        return null;
    }

    /// <summary>The process ended in the middle of a job, twice.</summary>
    private sealed class ReaderEndedException(string message) : Exception(message);

    private async Task<ReaderResult> RunAsync(TempFolder folder, ReaderRequest request, byte[] bytes, TimeSpan limit, CancellationToken ct)
    {
        Interlocked.Increment(ref _jobs);
        await File.WriteAllBytesAsync(Path.Combine(folder.Path, ReaderHost.Input), bytes, ct);
        await File.WriteAllTextAsync(Path.Combine(folder.Path, ReaderHost.Request), CoreJson.Serialize(request), ct);
        for (var attempt = 1; ; attempt++)
        {
            // The second attempt gets a fresh process: the first may have ended because the memory was short at that moment.
            var process = attempt == 1 && _idle.TryPop(out var idle) && idle.IsAlive ? idle : ReaderProcess.Start();
            var keep = false;
            try
            {
                if (await process.DoAsync(folder.Path, limit, ct))
                {
                    keep = process.WorkingSet < KeepBelowBytes;
                    return CoreJson.Deserialize<ReaderResult>(await File.ReadAllTextAsync(Path.Combine(folder.Path, ReaderHost.Result), ct));
                }

                logger.LogWarning("The reader process ended in the middle of a file (attempt {Attempt}, {Name}): {Reason}", attempt, request.Read?.FileName ?? "preview", process.Reason);
                if (attempt == 2)
                {
                    throw new ReaderEndedException(process.Reason);
                }
            }
            finally
            {
                if (keep && !_disposed)
                {
                    process.ExpiresAt = DateTime.UtcNow + IdleLimit;
                    _idle.Push(process);
                    _ = RemoveIdleAsync();
                }
                else
                {
                    process.Dispose();
                }
            }
        }
    }

    /// <summary>Ends the processes that have had nothing to do for a while.</summary>
    private async Task RemoveIdleAsync()
    {
        await Task.Delay(IdleLimit + TimeSpan.FromSeconds(1));
        var keep = new List<ReaderProcess>();
        while (_idle.TryPop(out var process))
        {
            if (!_disposed && process.ExpiresAt > DateTime.UtcNow && process.IsAlive)
            {
                keep.Add(process);
            }
            else
            {
                process.Dispose();
            }
        }

        foreach (var process in keep)
        {
            _idle.Push(process);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        while (_idle.TryPop(out var process))
        {
            process.Dispose();
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the process

    private sealed class ReaderProcess : IDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _error = new();

        private ReaderProcess(Process process)
        {
            _process = process;
            process.ErrorDataReceived += (_, e) =>
            {
                // A full stack writes thousands of lines: they have to be read, but only the first are of use.
                lock (_error)
                {
                    if (e.Data is { } line && _error.Length < 1500)
                    {
                        _error.AppendLine(line);
                    }
                }
            };
            process.BeginErrorReadLine();
        }

        public DateTime ExpiresAt { get; set; }

        public bool IsAlive => !_process.HasExited;

        public long WorkingSet
        {
            get
            {
                _process.Refresh();
                return _process.HasExited ? long.MaxValue : _process.WorkingSet64;
            }
        }

        /// <summary>Why the process ended, for the log and the history.</summary>
        public string Reason
        {
            get
            {
                lock (_error)
                {
                    return $"exit code {(_process.HasExited ? _process.ExitCode : 0)}. {_error}".Trim();
                }
            }
        }

        public static ReaderProcess Start()
        {
            var assembly = typeof(ReaderHost).Assembly.Location;
            var start = new ProcessStartInfo(DotnetHost())
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            start.ArgumentList.Add(assembly);
            start.ArgumentList.Add(ReaderHost.Argument);

            // The process that touches unknown files gets no secrets, and a limit for its memory (hexadecimal: 384 MB for the objects of .NET).
            foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("INVOICEMESH", StringComparison.OrdinalIgnoreCase) || k.StartsWith("MAT", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                start.Environment.Remove(name);
            }

            start.Environment["DOTNET_GCHeapHardLimit"] = "18000000";
            start.Environment["DOTNET_gcServer"] = "0";
            start.Environment["DOTNET_gcConcurrent"] = "0";
            start.Environment["DOTNET_TieredPGO"] = "0";
            start.Environment["DOTNET_DbgEnableMiniDump"] = "0";

            // The memory of the libraries (Skia) goes back to the system when a page is done; by default the C library keeps it for every thread. Measured with a scan of ten pages: 80 MB
            // instead of 145.
            start.Environment["DOTNET_GCConserveMemory"] = "5";
            start.Environment["MALLOC_ARENA_MAX"] = "2";
            start.Environment["MALLOC_TRIM_THRESHOLD_"] = "131072";
            start.Environment["MALLOC_MMAP_THRESHOLD_"] = "131072";
            return new ReaderProcess(Process.Start(start) ?? throw new InvalidOperationException("The reader process could not be started."));
        }

        /// <summary>The program <c>dotnet</c> this application runs on: in the image it is the process itself, otherwise it is found beside the runtime.</summary>
        private static string DotnetHost()
        {
            if (Environment.ProcessPath is { } self && Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                return self;
            }

            var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            var beside = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", name));
            return File.Exists(beside) ? beside : name;
        }

        /// <summary>Hands the process a job and waits for its answer. False when it ended instead of answering.</summary>
        /// <exception cref="TimeoutException">The job took too long; the process was stopped.</exception>
        public async Task<bool> DoAsync(string folder, TimeSpan limit, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(limit);
            try
            {
                await _process.StandardInput.WriteLineAsync(folder.AsMemory(), timeout.Token);
                await _process.StandardInput.FlushAsync(timeout.Token);
                if (await _process.StandardOutput.ReadLineAsync(timeout.Token) is not null)
                {
                    return true;
                }
            }
            catch (IOException)
            {
                // It ended before it took the job.
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"The reader process did not finish within {limit.TotalSeconds:0} seconds.");
            }

            await _process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
            return false;
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                ExternalProgram.Kill(_process);
            }

            _process.Dispose();
        }
    }
}
