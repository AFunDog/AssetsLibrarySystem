using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.AssetLibrary;
using AssetsLibrarySystem.Application.Services.AssetSearch;
using Serilog;

namespace AssetsLibrarySystem.Application.AgentTools;

public sealed class AgentToolDispatcher(
    IAssetSearchService searchService,
    IAssetLibraryService libraryService,
    IAgentBackendReadiness backendReadiness)
{
    private IAssetSearchService SearchService { get; } = searchService;
    private IAssetLibraryService LibraryService { get; } = libraryService;
    private IAgentBackendReadiness BackendReadiness { get; } = backendReadiness;

    public async Task<ListLibrariesResponse> ListLibrariesAsync(CancellationToken ct = default)
    {
        try
        {
            var libraries = await LibraryService.GetLibrariesAsync(ct).ConfigureAwait(false);
            var data = new ListLibrariesData(libraries.Select(item => new AgentLibrary(
                item.Id,
                item.Name,
                item.RootPath,
                item.Kind == LibraryKind.Clip ? "clip" : "standard",
                item.AssetCount)).ToArray());

            return new ListLibrariesResponse(
                AgentToolContract.SchemaVersion,
                Ok: true,
                data,
                Error: null,
                Warnings: []);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ListLibrariesFailure("cancelled", "素材库查询已取消。", retryable: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "外部智能体列出素材库失败。");
            return ListLibrariesFailure(
                "internal_error",
                "无法读取素材库，请检查 agents doctor 诊断结果后重试。",
                retryable: true);
        }
    }

    public async Task<SearchAssetsResponse> SearchAssetsAsync(
        SearchAssetsRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return Failure("invalid_arguments", "query 不能为空。", retryable: false);
        }

        var query = request.Query.Trim();
        var format = string.IsNullOrWhiteSpace(request.Format) ? null : request.Format.Trim();
        if (format is not null
            && !AgentToolCatalog.SupportedFormats.Contains(format, StringComparer.Ordinal))
        {
            return Failure(
                "invalid_arguments",
                $"format 必须是以下类型之一：{string.Join('、', AgentToolCatalog.SupportedFormats)}。",
                retryable: false);
        }

        var topK = request.TopK ?? 5;
        if (topK is < 1 or > 20)
        {
            return Failure("invalid_arguments", "topK 必须在 1 到 20 之间。", retryable: false);
        }

        AssetSearchResponseDocument searchResponse;
        try
        {
            await BackendReadiness.EnsureReadyAsync(ct).ConfigureAwait(false);
            searchResponse = await SearchService.SearchAsync(
                BackendReadiness.BaseUrl,
                query,
                candidateTopK: Math.Max(20, topK * 4),
                finalTopK: topK,
                assetFormat: format,
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failure("cancelled", "素材检索已取消。", retryable: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "外部智能体素材检索后端不可用。");
            return Failure(
                "backend_unavailable",
                "素材检索后端当前不可用，请检查 agents doctor 诊断结果后重试。",
                retryable: true);
        }

        try
        {
            var libraries = await LibraryService.GetLibrariesAsync(ct).ConfigureAwait(false);
            var results = searchResponse.Results
                .Select(item => MapSearchHit(item, libraries))
                .ToArray();

            return new SearchAssetsResponse(
                AgentToolContract.SchemaVersion,
                Ok: true,
                new SearchAssetsData(
                    searchResponse.Query,
                    new SearchAssetsFilters(format, topK),
                    results.Length,
                    searchResponse.ElapsedMs,
                    results),
                Error: null,
                Warnings: []);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failure("cancelled", "素材检索已取消。", retryable: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "外部智能体素材检索结果映射失败。");
            return Failure(
                "internal_error",
                "素材检索结果暂时无法读取，请检查 agents doctor 诊断结果后重试。",
                retryable: true);
        }
    }

    private static SearchAssetsResponse Failure(string code, string message, bool retryable) => new(
        AgentToolContract.SchemaVersion,
        Ok: false,
        Data: null,
        new AgentToolError(code, message, retryable),
        Warnings: []);

    private static ListLibrariesResponse ListLibrariesFailure(
        string code,
        string message,
        bool retryable) => new(
        AgentToolContract.SchemaVersion,
        Ok: false,
        Data: null,
        new AgentToolError(code, message, retryable),
        Warnings: []);

    private static AssetSearchHit MapSearchHit(
        AssetSearchDocument item,
        IReadOnlyList<LibraryWorkspace> libraries)
    {
        var openPath = string.IsNullOrWhiteSpace(item.OpenPath) ? item.CurrentPath : item.OpenPath;
        var libraryId = FindLibraryId(item.CurrentPath, libraries);
        var segment = item.SegmentIndex is int segmentIndex
            ? new AssetSegment(segmentIndex, item.StartTime, item.EndTime)
            : null;

        return new AssetSearchHit(
            item.AssetUid,
            libraryId,
            item.AssetName,
            item.AssetType,
            item.CurrentPath,
            openPath,
            item.Description,
            item.CombinedScore ?? item.RerankScore,
            segment,
            item.FileVariants.Select(file => new AssetVariant(file.Path, file.ScaleX)).ToArray());
    }

    private static long? FindLibraryId(
        string assetPath,
        IReadOnlyList<LibraryWorkspace> libraries)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
        {
            return null;
        }

        var fullAssetPath = Path.GetFullPath(assetPath);
        return libraries
            .Select(library => new
            {
                library.Id,
                RootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(library.RootPath))
            })
            .Where(library => IsPathWithinRoot(fullAssetPath, library.RootPath))
            .OrderByDescending(library => library.RootPath.Length)
            .Select(library => (long?)library.Id)
            .FirstOrDefault();
    }

    private static bool IsPathWithinRoot(string fullAssetPath, string rootPath)
    {
        var relativePath = Path.GetRelativePath(rootPath, fullAssetPath);
        return relativePath == "."
            || (!relativePath.Equals("..", StringComparison.Ordinal)
                && !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !Path.IsPathRooted(relativePath));
    }
}
