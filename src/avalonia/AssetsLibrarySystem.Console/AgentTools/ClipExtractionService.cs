using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.Application.Infrastructure;
using AssetsLibrarySystem.ConsoleHost.Mcp;
using Serilog;

namespace AssetsLibrarySystem.ConsoleHost.AgentTools;

public sealed class ClipExtractionService
{
    public async Task<ExtractClipResponse> ExtractAsync(
        ExtractClipRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Input) || request.End <= request.Start)
        {
            return Error("invalid_arguments", "input 不能为空，且 end 必须大于 start。", retryable: false);
        }

        if (!File.Exists(request.Input))
        {
            return Error("asset_not_found", $"输入视频不存在：{request.Input}", retryable: false);
        }

        string outputPath;
        try
        {
            outputPath = GuessOutputPath(request.Input, request.Start, request.End, request.Output);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Error("invalid_arguments", "输出路径无效。", retryable: false);
        }

        if (File.Exists(outputPath) && request.Overwrite is not true)
        {
            return Error("output_conflict", $"输出文件已存在：{outputPath}", retryable: false);
        }

        var script = Path.Combine(SharedDataPathHelper.GetRepositoryRoot(), "scripts", "extract_clip.py");
        if (!File.Exists(script))
        {
            return Error("backend_unavailable", $"找不到截取脚本：{script}", retryable: false);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "python",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(script);
        startInfo.ArgumentList.Add("--input");
        startInfo.ArgumentList.Add(request.Input);
        startInfo.ArgumentList.Add("--start");
        startInfo.ArgumentList.Add(request.Start.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--end");
        startInfo.ArgumentList.Add(request.End.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(outputPath);
        if (request.Reencode is true)
        {
            startInfo.ArgumentList.Add("--reencode");
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return Error("backend_unavailable", "无法启动 python。", retryable: true);
            }

            var capture = await ProcessOutputReader.ReadToEndAsync(process, ct).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                Log.Warning(
                    "extract_clip 失败: exit={Exit} stderr={Stderr}",
                    process.ExitCode,
                    capture.Stderr);
                var message = string.IsNullOrWhiteSpace(capture.Stderr) ? capture.Stdout : capture.Stderr;
                return Error("backend_unavailable", message.Trim(), retryable: true);
            }

            return new ExtractClipResponse(
                AgentToolContract.SchemaVersion,
                Ok: true,
                new ExtractClipData(outputPath, capture.Stdout.Trim()),
                Error: null,
                Warnings: []);
        }
        catch (OperationCanceledException)
        {
            return Error("cancelled", "片段导出已取消。", retryable: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "extract_clip 执行异常。");
            return Error("internal_error", "片段导出失败，请检查 stderr 日志。", retryable: false);
        }
    }

    private static ExtractClipResponse Error(string code, string message, bool retryable) => new(
        AgentToolContract.SchemaVersion,
        Ok: false,
        Data: null,
        new AgentToolError(code, message, retryable),
        Warnings: []);

    private static string GuessOutputPath(string input, double start, double end, string? output)
    {
        if (!string.IsNullOrWhiteSpace(output))
        {
            return Path.GetFullPath(output);
        }

        var path = Path.GetFullPath(input);
        var name = $"{Path.GetFileNameWithoutExtension(path)}_{start:g}-{end:g}s.mp4";
        return Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, name);
    }
}
