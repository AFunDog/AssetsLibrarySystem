using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.ConsoleHost;
using AssetsLibrarySystem.ConsoleHost.Mcp;
using ModelContextProtocol.Client;
using System.Text.Json;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class McpProtocolIntegrationTests
{
    [Fact]
    public async Task RetrievalProfile_AdvertisesStructuredReadOnlyTools()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"als-mcp-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataRoot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var environment = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        environment["DATA_ROOT"] = dataRoot;
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "assets-library-system-tests",
            Command = "dotnet",
            Arguments = [typeof(ConsoleCommandRunner).Assembly.Location, "mcp"],
            WorkingDirectory = FindRepositoryRoot(),
            InheritEnvironmentVariables = false,
            EnvironmentVariables = environment
        });
        try
        {
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);

            var search = Assert.Single(tools, item => item.Name == AgentToolNames.SearchAssets);
            Assert.NotNull(search.ProtocolTool.OutputSchema);
            Assert.True(search.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.False(search.ProtocolTool.Annotations?.DestructiveHint);
            Assert.Contains("本地素材", client.ServerInstructions);
            Assert.Contains(tools, item => item.Name == AgentToolNames.ListLibraries);
            Assert.DoesNotContain(tools, item => item.Name == AgentToolNames.ExtractClip);

            using var functionSchema = JsonDocument.Parse(ToolSchemaExporter.ExportOpenAiToolsJson());
            var functionSearch = functionSchema.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("function").GetProperty("name").GetString()
                    == AgentToolNames.SearchAssets);
            var functionProperties = functionSearch.GetProperty("function")
                .GetProperty("parameters")
                .GetProperty("properties")
                .EnumerateObject()
                .Select(item => item.Name)
                .Order()
                .ToArray();
            var mcpProperties = search.ProtocolTool.InputSchema
                .GetProperty("properties")
                .EnumerateObject()
                .Select(item => item.Name)
                .Order()
                .ToArray();
            Assert.Equal(functionProperties, mcpProperties);

            var invalidSearch = await client.CallToolAsync(
                AgentToolNames.SearchAssets,
                new Dictionary<string, object?> { ["query"] = "" },
                cancellationToken: timeout.Token);
            Assert.True(invalidSearch.IsError);
            Assert.Equal(
                "invalid_arguments",
                invalidSearch.StructuredContent?.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, recursive: true);
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, "src", "avalonia")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("无法定位仓库根目录。");
    }
}
