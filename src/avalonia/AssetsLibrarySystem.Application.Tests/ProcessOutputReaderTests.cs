using System.Diagnostics;
using AssetsLibrarySystem.ConsoleHost.Mcp;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class ProcessOutputReaderTests
{
    [Fact]
    public async Task ReadToEndAsync_DrainsStdoutAndStderrConcurrently()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "python",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(
            "import sys; sys.stdout.write('o' * 1048576); sys.stdout.flush(); " +
            "sys.stderr.write('e' * 1048576); sys.stderr.flush()");

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 Python 测试进程。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            var output = await ProcessOutputReader.ReadToEndAsync(process, timeout.Token);

            Assert.Equal(1_048_576, output.Stdout.Length);
            Assert.Equal(1_048_576, output.Stderr.Length);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
