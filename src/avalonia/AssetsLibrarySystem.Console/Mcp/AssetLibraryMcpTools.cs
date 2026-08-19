using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.Infrastructure;
using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.AssetLibrary;
using AssetsLibrarySystem.Application.Services.AssetSearch;
using AssetsLibrarySystem.Application.Services.BackendLauncher;
using ModelContextProtocol.Server;
using Serilog;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

[McpServerToolType]
public sealed class AssetLibraryMcpTools
{
    private IAssetSearchService SearchService { get; }
    private IAssetLibraryService LibraryService { get; }
    private IBackendLauncher BackendLauncher { get; }

    public AssetLibraryMcpTools(
        IAssetSearchService searchService,
        IAssetLibraryService libraryService,
        IBackendLauncher backendLauncher)
    {
        SearchService = searchService;
        LibraryService = libraryService;
        BackendLauncher = backendLauncher;
    }

    [McpServerTool(Name = ToolDefinitions.SearchName), Description(ToolDefinitions.SearchDescription)]
    public async Task<string> SearchAssets(
        [Description("自然语言描述")] string query,
        [Description("限定素材类型：图片/视频/视频剪辑/音频/文本")] string? format = null,
        [Description("返回条数，默认 5，最大 20")] int top_k = 5,
        CancellationToken ct = default)
    {
        var topK = Math.Clamp(top_k <= 0 ? 5 : top_k, 1, 20);
        var response = await SearchService.SearchAsync(
            BackendLauncher.BaseUrl,
            query,
            candidateTopK: Math.Max(20, topK * 4),
            finalTopK: topK,
            assetFormat: string.IsNullOrWhiteSpace(format) ? null : format,
            ct: ct).ConfigureAwait(false);

        var payload = new
        {
            query = response.Query,
            results = response.Results.Select(item => new
            {
                name = item.AssetName,
                type = item.AssetType,
                path = item.CurrentPath,
                openPath = string.IsNullOrWhiteSpace(item.OpenPath) ? item.CurrentPath : item.OpenPath,
                description = item.Description,
                score = item.CombinedScore ?? item.RerankScore,
                isSegment = item.IsSegmentResult,
                startTime = item.StartTime,
                endTime = item.EndTime,
                variants = item.FileVariants.Select(file => new { path = file.Path, scaleX = file.ScaleX })
            })
        };
        return JsonSerializer.Serialize(payload);
    }

    [McpServerTool(Name = ToolDefinitions.ListLibrariesName), Description(ToolDefinitions.ListLibrariesDescription)]
    public async Task<string> ListLibraries(CancellationToken ct = default)
    {
        var libraries = await LibraryService.GetLibrariesAsync(ct).ConfigureAwait(false);
        var payload = libraries.Select(item => new
        {
            id = item.Id,
            name = item.Name,
            rootPath = item.RootPath,
            kind = item.Kind == LibraryKind.Clip ? "clip" : "standard",
            assetCount = item.AssetCount
        });
        return JsonSerializer.Serialize(payload);
    }

    [McpServerTool(Name = ToolDefinitions.ExtractClipName), Description(ToolDefinitions.ExtractClipDescription)]
    public async Task<string> ExtractClip(
        [Description("输入视频绝对路径")] string input,
        [Description("开始时间（秒）")] double start,
        [Description("结束时间（秒）")] double end,
        [Description("输出路径，可省略")] string? output = null,
        [Description("是否精确重编码")] bool reencode = false,
        CancellationToken ct = default)
    {
        if (end <= start)
        {
            return JsonSerializer.Serialize(new { error = "end 必须大于 start" });
        }

        var script = Path.Combine(SharedDataPathHelper.GetRepositoryRoot(), "scripts", "extract_clip.py");
        if (!File.Exists(script))
        {
            return JsonSerializer.Serialize(new { error = $"找不到截取脚本：{script}" });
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
        startInfo.ArgumentList.Add(input);
        startInfo.ArgumentList.Add("--start");
        startInfo.ArgumentList.Add(start.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--end");
        startInfo.ArgumentList.Add(end.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(output))
        {
            startInfo.ArgumentList.Add("--output");
            startInfo.ArgumentList.Add(output);
        }

        if (reencode)
        {
            startInfo.ArgumentList.Add("--reencode");
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return JsonSerializer.Serialize(new { error = "无法启动 python" });
            }

            var outputCapture = await ProcessOutputReader.ReadToEndAsync(process, ct).ConfigureAwait(false);
            var stdout = outputCapture.Stdout;
            var stderr = outputCapture.Stderr;
            if (process.ExitCode != 0)
            {
                Log.Warning("extract_clip 失败: exit={Exit} stderr={Stderr}", process.ExitCode, stderr);
                return JsonSerializer.Serialize(new { error = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr });
            }

            return JsonSerializer.Serialize(new { output = GuessOutputPath(input, start, end, output), message = stdout.Trim() });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message });
        }
    }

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
