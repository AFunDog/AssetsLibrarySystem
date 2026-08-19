using System.Collections.Generic;

namespace AssetsLibrarySystem.Application.AgentTools;

public static class AgentToolCatalog
{
    public const string SearchTitle = "搜索本地素材";
    public const string SearchDescription =
        "当用户要求查找、定位、挑选或列出符合自然语言描述的本地素材时调用。检索图片、视频、视频剪辑、音频或文本，返回已存在文件的本机路径、相关度、可打开路径、片段时间和图片倍率变体；本工具不生成素材或答案。";

    public const string ListLibrariesTitle = "列出本地素材库";
    public const string ListLibrariesDescription =
        "列出已登记的本地素材库及其稳定 ID、名称、根路径、类型和素材数量。仅在用户询问素材库，或搜索前确实需要确定库范围时调用。";

    public const string ExtractClipTitle = "导出视频片段";
    public const string ExtractClipDescription =
        "仅在用户明确要求把检索到的视频时间段导出为新文件时调用。该工具会写入本地文件，默认检索配置不提供此工具。";

    public const string ServerInstructions =
        "本服务用于检索运行服务这台机器上的本地素材。用户要求查找、定位或挑选素材时优先调用 search_assets；询问有哪些素材库时调用 list_libraries。返回的 path 和 openPath 是本机文件路径，不是 URL；实际打开文件时优先使用 openPath。视频片段使用 segment.startTime 和 segment.endTime，不得臆造文件或时间范围。本服务返回素材候选，不生成问答内容。";

    public static IReadOnlyList<string> SupportedFormats { get; } =
        ["图片", "视频", "视频剪辑", "音频", "文本"];
}
