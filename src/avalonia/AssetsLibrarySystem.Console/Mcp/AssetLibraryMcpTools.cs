using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.AgentTools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

[McpServerToolType]
public sealed class AssetLibraryMcpTools(AgentToolDispatcher dispatcher)
{
    private AgentToolDispatcher Dispatcher { get; } = dispatcher;

    [McpServerTool(
        Name = AgentToolNames.SearchAssets,
        Title = AgentToolCatalog.SearchTitle,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(SearchAssetsResponse))]
    [Description(AgentToolCatalog.SearchDescription)]
    public async Task<CallToolResult> SearchAssets(
        [Description("要查找的素材自然语言描述；描述画面、声音、内容或用途，不要填写答案模板。")] string query,
        [Description("限定素材类型：图片/视频/视频剪辑/音频/文本")] string? format = null,
        [Description("返回条数，默认 5，范围 1 到 20。")] int topK = 5,
        CancellationToken ct = default)
    {
        var response = await Dispatcher.SearchAssetsAsync(
            new SearchAssetsRequest(query, format, topK),
            ct).ConfigureAwait(false);
        return McpToolResultFactory.Create(response, isError: !response.Ok);
    }

    [McpServerTool(
        Name = AgentToolNames.ListLibraries,
        Title = AgentToolCatalog.ListLibrariesTitle,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ListLibrariesResponse))]
    [Description(AgentToolCatalog.ListLibrariesDescription)]
    public async Task<CallToolResult> ListLibraries(CancellationToken ct = default)
    {
        var response = await Dispatcher.ListLibrariesAsync(ct).ConfigureAwait(false);
        return McpToolResultFactory.Create(response, isError: !response.Ok);
    }
}
