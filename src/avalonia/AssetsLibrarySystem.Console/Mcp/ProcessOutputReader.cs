using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

internal sealed record ProcessOutput(string Stdout, string Stderr);

internal static class ProcessOutputReader
{
    public static async Task<ProcessOutput> ReadToEndAsync(Process process, CancellationToken ct)
    {
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(ct)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }

        return new ProcessOutput(await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}
