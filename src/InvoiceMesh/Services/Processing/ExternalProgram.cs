using System.ComponentModel;
using System.Diagnostics;

namespace InvoiceMesh.Services.Processing;

/// <summary>What a program wrote and how it ended. <see cref="Installed"/> is false when it is not on this system.</summary>
public sealed record ProgramResult(int ExitCode, string Output, string Error, bool Installed = true);

/// <summary>Runs the programs of the image (Tesseract, Poppler): without a shell, with a time limit, the whole process tree ends with it.</summary>
public static class ExternalProgram
{
    public static async Task<ProgramResult> RunAsync(string file, IEnumerable<string> arguments, string? workingDirectory, TimeSpan limit, CancellationToken ct = default)
    {
        var start = new ProcessStartInfo(file)
        {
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
            return new ProgramResult(-1, "", $"{file} ist nicht installiert.", Installed: false);
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(limit);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                return new ProgramResult(process.ExitCode, await output, await error);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
    }
}
