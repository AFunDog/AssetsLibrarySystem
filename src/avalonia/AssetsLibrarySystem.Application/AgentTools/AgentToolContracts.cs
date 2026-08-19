namespace AssetsLibrarySystem.Application.AgentTools;

public static class AgentToolContract
{
    public const int SchemaVersion = 1;
}

public static class AgentToolNames
{
    public const string SearchAssets = "search_assets";
    public const string ListLibraries = "list_libraries";
    public const string ExtractClip = "extract_clip";
}

public sealed record SearchAssetsRequest(
    string Query,
    string? Format = null,
    int? TopK = null);

public sealed record SearchAssetsResponse(
    int SchemaVersion,
    bool Ok,
    SearchAssetsData? Data,
    AgentToolError? Error,
    string[] Warnings);

public sealed record SearchAssetsData(
    string Query,
    SearchAssetsFilters Filters,
    int ReturnedCount,
    double ElapsedMs,
    AssetSearchHit[] Results);

public sealed record SearchAssetsFilters(
    string? Format,
    int TopK);

public sealed record AssetSearchHit(
    string AssetId,
    long? LibraryId,
    string Name,
    string Type,
    string Path,
    string OpenPath,
    string Description,
    float Score,
    AssetSegment? Segment,
    AssetVariant[] Variants);

public sealed record AssetSegment(
    int Index,
    double? StartTime,
    double? EndTime);

public sealed record AssetVariant(
    string Path,
    int ScaleX);

public sealed record AgentToolError(
    string Code,
    string Message,
    bool Retryable);

public sealed record ListLibrariesResponse(
    int SchemaVersion,
    bool Ok,
    ListLibrariesData? Data,
    AgentToolError? Error,
    string[] Warnings);

public sealed record ListLibrariesData(
    AgentLibrary[] Libraries);

public sealed record AgentLibrary(
    long Id,
    string Name,
    string RootPath,
    string Kind,
    int AssetCount);

public sealed record ExtractClipResponse(
    int SchemaVersion,
    bool Ok,
    ExtractClipData? Data,
    AgentToolError? Error,
    string[] Warnings);

public sealed record ExtractClipData(
    string OutputPath,
    string Message);

public sealed record ExtractClipRequest(
    string Input,
    double Start,
    double End,
    string? Output = null,
    bool? Reencode = null,
    bool? Overwrite = null);
