using System.Text.Json;
using AssetsLibrarySystem.Application.AgentTools;
using ModelContextProtocol.Protocol;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

internal static class McpToolResultFactory
{
    public static CallToolResult Create<T>(T response, bool isError)
    {
        var structuredContent = JsonSerializer.SerializeToElement(response, AgentToolJson.Options);
        return new CallToolResult
        {
            StructuredContent = structuredContent,
            Content = [new TextContentBlock { Text = structuredContent.GetRawText() }],
            IsError = isError
        };
    }
}
