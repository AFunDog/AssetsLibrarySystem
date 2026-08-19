using System.Text.Json;
using AssetsLibrarySystem.ConsoleHost.Mcp;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class ToolSchemaExporterTests
{
    [Fact]
    public void ExportOpenAiToolsJson_ContainsRequiredSearchContract()
    {
        using var document = JsonDocument.Parse(ToolSchemaExporter.ExportOpenAiToolsJson());
        var tools = document.RootElement;
        Assert.Equal(JsonValueKind.Array, tools.ValueKind);

        var search = tools.EnumerateArray()
            .Single(item => item.GetProperty("function").GetProperty("name").GetString() == "search_assets");
        Assert.Equal("function", search.GetProperty("type").GetString());

        var parameters = search.GetProperty("function").GetProperty("parameters");
        var required = parameters.GetProperty("required").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("query", required);

        var formatEnum = parameters.GetProperty("properties").GetProperty("format").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("图片", formatEnum);
        Assert.Contains("视频剪辑", formatEnum);
    }

    [Fact]
    public void ExportOpenAiToolsJson_IncludesListAndExtract()
    {
        using var document = JsonDocument.Parse(ToolSchemaExporter.ExportOpenAiToolsJson());
        var names = document.RootElement.EnumerateArray()
            .Select(item => item.GetProperty("function").GetProperty("name").GetString())
            .ToArray();
        Assert.Contains("list_libraries", names);
        Assert.Contains("extract_clip", names);
    }
}
