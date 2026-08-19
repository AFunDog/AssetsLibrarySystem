using System.Collections.Generic;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

internal static class ToolDefinitions
{
    public const string SearchName = "search_assets";
    public const string SearchDescription =
        "用自然语言在本地素材库中检索图片、视频、音频或文本，返回路径和相关度。视频剪辑结果含起止秒；图片含 openPath（默认打开的最大尺寸）。";

    public const string ListLibrariesName = "list_libraries";
    public const string ListLibrariesDescription = "列出已登记的本地素材库（id、名称、根路径、类型、素材数量）。";

    public const string ExtractClipName = "extract_clip";
    public const string ExtractClipDescription =
        "按起止秒从视频文件截取片段。默认关键帧拷贝；reencode=true 时逐帧精确重编码。";

    public static readonly IReadOnlyList<string> FormatEnum = ["图片", "视频", "视频剪辑", "音频", "文本"];
}
