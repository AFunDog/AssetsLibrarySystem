using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

public static class ToolSchemaExporter
{
    public static string ExportOpenAiToolsJson()
    {
        var tools = new JsonArray
        {
            Function(
                ToolDefinitions.SearchName,
                ToolDefinitions.SearchDescription,
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["query"] = Prop("string", "自然语言描述"),
                        ["format"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["description"] = "限定素材类型",
                            ["enum"] = EnumArray(ToolDefinitions.FormatEnum)
                        },
                        ["top_k"] = new JsonObject
                        {
                            ["type"] = "integer",
                            ["description"] = "返回条数，默认 5，最大 20",
                            ["minimum"] = 1,
                            ["maximum"] = 20
                        }
                    },
                    ["required"] = new JsonArray { "query" }
                }),
            Function(
                ToolDefinitions.ListLibrariesName,
                ToolDefinitions.ListLibrariesDescription,
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject()
                }),
            Function(
                ToolDefinitions.ExtractClipName,
                ToolDefinitions.ExtractClipDescription,
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["input"] = Prop("string", "输入视频绝对路径"),
                        ["start"] = Prop("number", "开始时间（秒）"),
                        ["end"] = Prop("number", "结束时间（秒），必须大于 start"),
                        ["output"] = Prop("string", "输出路径，可省略"),
                        ["reencode"] = Prop("boolean", "是否精确重编码，默认 false")
                    },
                    ["required"] = new JsonArray { "input", "start", "end" }
                })
        };

        return tools.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private static JsonObject Function(string name, string description, JsonObject parameters)
        => new()
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = parameters
            }
        };

    private static JsonObject Prop(string type, string description)
        => new()
        {
            ["type"] = type,
            ["description"] = description
        };

    private static JsonArray EnumArray(IReadOnlyList<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }
}
