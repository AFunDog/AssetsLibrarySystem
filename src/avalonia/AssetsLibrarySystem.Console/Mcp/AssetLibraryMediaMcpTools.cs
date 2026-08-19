using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.ConsoleHost.AgentTools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

[McpServerToolType]
public sealed class AssetLibraryMediaMcpTools(ClipExtractionService clipExtractionService)
{
    private ClipExtractionService ClipExtractionService { get; } = clipExtractionService;

    [McpServerTool(
        Name = AgentToolNames.ExtractClip,
        Title = AgentToolCatalog.ExtractClipTitle,
        ReadOnly = false,
        Destructive = true,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ExtractClipResponse))]
    [Description(AgentToolCatalog.ExtractClipDescription)]
    public async Task<CallToolResult> ExtractClip(
        [Description("输入视频的本机绝对路径。")] string input,
        [Description("片段开始时间，单位秒。")] double start,
        [Description("片段结束时间，单位秒，必须大于 start。")] double end,
        [Description("输出路径；省略时在输入文件旁生成名称。")] string? output = null,
        [Description("是否逐帧精确重编码，默认 false。")] bool reencode = false,
        [Description("输出已存在时是否允许覆盖，默认 false。")] bool overwrite = false,
        CancellationToken ct = default)
    {
        var response = await ClipExtractionService.ExtractAsync(
            new ExtractClipRequest(input, start, end, output, reencode, overwrite),
            ct).ConfigureAwait(false);
        return McpToolResultFactory.Create(response, isError: !response.Ok);
    }
}
