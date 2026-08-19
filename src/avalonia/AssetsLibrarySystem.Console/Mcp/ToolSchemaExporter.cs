using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using AssetsLibrarySystem.Application.AgentTools;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

public static class ToolSchemaExporter
{
    public static string ExportOpenAiToolsJson(string profile = "retrieval")
    {
        var tools = new JsonArray
        {
            Function(
                AgentToolNames.SearchAssets,
                AgentToolCatalog.SearchDescription,
                ObjectSchema(
                    new JsonObject
                    {
                        ["query"] = Prop("string", "要查找的素材自然语言描述。"),
                        ["format"] = NullableEnumProp(
                            "限定素材类型；null 表示跨类型检索。",
                            AgentToolCatalog.SupportedFormats),
                        ["topK"] = new JsonObject
                        {
                            ["type"] = NullableType("integer"),
                            ["description"] = "返回条数；null 使用默认值 5，范围 1 到 20。",
                            ["minimum"] = 1,
                            ["maximum"] = 20
                        }
                    },
                    ["query", "format", "topK"])),
            Function(
                AgentToolNames.ListLibraries,
                AgentToolCatalog.ListLibrariesDescription,
                ObjectSchema(new JsonObject(), []))
        };

        if (string.Equals(profile, "media", StringComparison.OrdinalIgnoreCase))
        {
            tools.Add(Function(
                AgentToolNames.ExtractClip,
                AgentToolCatalog.ExtractClipDescription,
                ObjectSchema(
                    new JsonObject
                    {
                        ["input"] = Prop("string", "输入视频的本机绝对路径。"),
                        ["start"] = Prop("number", "片段开始时间，单位秒。"),
                        ["end"] = Prop("number", "片段结束时间，单位秒，必须大于 start。"),
                        ["output"] = NullableProp("string", "输出路径；null 时自动生成。"),
                        ["reencode"] = NullableProp("boolean", "是否逐帧精确重编码；null 使用 false。"),
                        ["overwrite"] = NullableProp("boolean", "是否允许覆盖已有输出；null 使用 false。")
                    },
                    ["input", "start", "end", "output", "reencode", "overwrite"])));
        }

        return tools.ToJsonString(AgentToolJson.Options);
    }

    private static JsonObject Function(string name, string description, JsonObject parameters) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["strict"] = true,
            ["parameters"] = parameters
        }
    };

    private static JsonObject ObjectSchema(JsonObject properties, IReadOnlyList<string> required)
    {
        var requiredArray = new JsonArray();
        foreach (var name in required)
        {
            requiredArray.Add(name);
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = requiredArray,
            ["additionalProperties"] = false
        };
    }

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description
    };

    private static JsonObject NullableProp(string type, string description) => new()
    {
        ["type"] = NullableType(type),
        ["description"] = description
    };

    private static JsonObject NullableEnumProp(string description, IReadOnlyList<string> values)
    {
        var enumValues = new JsonArray();
        enumValues.Add((JsonNode?)null);
        foreach (var value in values)
        {
            enumValues.Add(value);
        }

        return new JsonObject
        {
            ["type"] = NullableType("string"),
            ["description"] = description,
            ["enum"] = enumValues
        };
    }

    private static JsonArray NullableType(string type) => new(type, "null");
}
