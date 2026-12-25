using System.ComponentModel;
using System.Diagnostics;

namespace InvoiceMesh.Services.Processing;

/// <summary>What a program wrote and how it ended. <see cref="Installed"/> is false when it is not on this system.</summary>
public sealed record ProgramResult(int ExitCode, string Output, string Error, bool Installed = true);

/// <summary>Runs the programs of the image (Tesseract, Poppler): without a shell, with a time limit, the whole process tree ends with it.</summary>
public static class ExternalProgram
{
    /// <summary>What a program says about a damaged file can be endless; its first lines are enough for the history.</summary>
    private const int MaxError = 4000;

    /// <summary>Runs a program and collects its output as text.</summary>
    /// <param name="input">Writes what the program reads from its standard input; nothing when null.</param>
    /// <exception cref="TimeoutException">The program did not end within <paramref name="limit"/> and was stopped.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled; the program was stopped.</exception>
    public static async Task<ProgramResult> RunAsync(string file, IEnumerable<string> arguments, string? workingDirectory, TimeSpan limit, CancellationToken ct = default, Action<Stream>? input = null)
    {
        var text = "";
        var result = await RunAsync(file, arguments, workingDirectory, limit, async (stream, token) =>
        {
            using var reader = new StreamReader(stream);
            text = await reader.ReadToEndAsync(token);
        }, input, ct);
        return result with { Output = text };
    }

    /// <summary>Runs a program and hands its output over as a stream while it runs (an image, which needs no file on the way). <paramref name="output"/> has to read it to the end.</summary>
    public static async Task<ProgramResult> RunAsync(string file, IEnumerable<string> arguments, string? workingDirectory, TimeSpan limit, Func<Stream, CancellationToken, Task> output, Action<Stream>? input, CancellationToken ct)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
        };
        foreach (var a in arguments)
        {
            start.ArgumentList.Add(a);
        }

        start.Environment["OMP_THREAD_LIMIT"] = "2";
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException($"{file} could not be started.");
        }
        catch (Win32Exception)
        {
            return new ProgramResult(-1, "", $"{file} is not installed.", Installed: false);
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(limit);
            try
            {
                var error = ReadHeadAsync(process.StandardError, timeout.Token);
                var written = Task.Run(() => Write(process, input), CancellationToken.None);
                await output(process.StandardOutput.BaseStream, timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                await written;
                return new ProgramResult(process.ExitCode, "", await error);
            }
            catch (Exception ex)
            {
                Kill(process);
                if (ex is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"{file} did not end within {limit.TotalSeconds:0} seconds.");
                }

                throw;
            }
        }
    }

    internal static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // it ended by itself in the meantime
        }
    }

    private static void Write(Process process, Action<Stream>? input)
    {
        try
        {
            using var stream = process.StandardInput.BaseStream;
            input?.Invoke(stream);
        }
        catch (IOException)
        {
            // The program ended before it read everything; its exit code and its message say why.
        }
    }

    /// <summary>Reads to the end, so that the program never waits for a reader, and keeps the beginning.</summary>
    private static async Task<string> ReadHeadAsync(StreamReader reader, CancellationToken ct)
    {
        var head = new System.Text.StringBuilder();
        var buffer = new char[2048];
        int read;
        while ((read = await reader.ReadAsync(buffer, ct)) > 0)
        {
            head.Append(buffer, 0, Math.Min(read, Math.Max(0, MaxError - head.Length)));
        }

        return head.ToString();
    }
}
