using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.Infrastructure;
using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.AssetDescription;
using Serilog;

namespace AssetsLibrarySystem.Application.Services.AssetSearch;

public sealed record AssetSearchPipelineRequest(
    string BackendBaseUrl,
    string Query,
    int CandidateTopK,
    int FinalTopK,
    string? AssetFormat,
    int ExpandedCandidateTopK,
    int RerankTopK);

public interface IAssetSearchPipeline
{
    Task<AssetSearchResponseDocument> ExecuteAsync(
        AssetSearchPipelineRequest request,
        CancellationToken ct = default);
}

public interface IRerankCandidateSelector
{
    IReadOnlyList<VectorCandidateRecord> Select(
        IReadOnlyList<VectorCandidateRecord> candidates,
        SearchRetrievalParameters parameters);
}

public sealed class RerankCandidateSelector : IRerankCandidateSelector
{
    public IReadOnlyList<VectorCandidateRecord> Select(
        IReadOnlyList<VectorCandidateRecord> candidates,
        SearchRetrievalParameters parameters) =>
        candidates.Take(Math.Min(candidates.Count, parameters.RerankTopK)).ToArray();
}

public sealed class AssetSearchPipeline : IAssetSearchPipeline
{
    private ISearchModelOptionsProvider SearchModelOptionsProvider { get; }
    private ISearchParameterNormalizer ParameterNormalizer { get; }
    private IAssetFormatResolver AssetFormatResolver { get; }
    private IVectorRecordRepository VectorRecordRepository { get; }
    private IQueryEmbeddingClient QueryEmbeddingClient { get; }
    private IVectorCandidateRetriever VectorCandidateRetriever { get; }
    private IRerankCandidateSelector RerankCandidateSelector { get; }
    private IRerankClient RerankClient { get; }
    private IScoreFusionService ScoreFusionService { get; }
    private ISearchResultAggregator SearchResultAggregator { get; }
    private IAssetDescriptionStore DescriptionStore { get; }

    public AssetSearchPipeline(
        ISearchModelOptionsProvider searchModelOptionsProvider,
        ISearchParameterNormalizer parameterNormalizer,
        IAssetFormatResolver assetFormatResolver,
        IVectorRecordRepository vectorRecordRepository,
        IQueryEmbeddingClient queryEmbeddingClient,
        IVectorCandidateRetriever vectorCandidateRetriever,
        IRerankCandidateSelector rerankCandidateSelector,
        IRerankClient rerankClient,
        IScoreFusionService scoreFusionService,
        ISearchResultAggregator searchResultAggregator,
        IAssetDescriptionStore descriptionStore)
    {
        SearchModelOptionsProvider = searchModelOptionsProvider;
        ParameterNormalizer = parameterNormalizer;
        AssetFormatResolver = assetFormatResolver;
        VectorRecordRepository = vectorRecordRepository;
        QueryEmbeddingClient = queryEmbeddingClient;
        VectorCandidateRetriever = vectorCandidateRetriever;
        RerankCandidateSelector = rerankCandidateSelector;
        RerankClient = rerankClient;
        ScoreFusionService = scoreFusionService;
        SearchResultAggregator = searchResultAggregator;
        DescriptionStore = descriptionStore;
    }

    public async Task<AssetSearchResponseDocument> ExecuteAsync(
        AssetSearchPipelineRequest request,
        CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var parameters = ParameterNormalizer.Normalize(
            request.Query,
            request.CandidateTopK,
            request.FinalTopK,
            request.ExpandedCandidateTopK,
            request.RerankTopK);
        var formatResolution = AssetFormatResolver.Resolve(parameters.Query, request.AssetFormat);
        var searchModels = SearchModelOptionsProvider.Current;
        var embeddingModelKey = searchModels.EmbeddingModelKey;

        var records = await VectorRecordRepository.LoadAsync(embeddingModelKey, ct).ConfigureAwait(false);
        if (records.Count == 0)
        {
            throw new InvalidOperationException(
                $"当前没有可检索的素材描述。向量模型 {embeddingModelKey} 下无任何向量，请先在素材库中生成描述并完成向量化。");
        }

        var filteredRecords = AssetFormatResolver.Filter(records, formatResolution.AssetFormat);
        if (filteredRecords.Count == 0)
        {
            // 常见原因：更换 embedding 模型/维度后未为新模型重新向量化，
            // 旧模型下的向量不会被新模型检索到。给出类型分布帮助定位。
            var availableTypes = records
                .Select(record => record.AssetType)
                .Where(type => !string.IsNullOrWhiteSpace(type))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(type => type, StringComparer.Ordinal);
            var typeSummary = availableTypes.Any() ? string.Join("、", availableTypes) : "(无)";
            throw new InvalidOperationException(
                $"未找到符合条件的素材。向量模型 {embeddingModelKey} 下仅有类型：{typeSummary}；若缺少所需类型，请先在素材库中为该类型素材生成描述并完成向量化（更换模型后需重新向量化）。");
        }

        var queryVectorResponse = await QueryEmbeddingClient
            .EmbedQueryAsync(request.BackendBaseUrl, parameters.Query, searchModels, ct)
            .ConfigureAwait(false);
        var vectorRetrieval = await VectorCandidateRetriever
            .RetrieveAsync(
                embeddingModelKey,
                filteredRecords,
                queryVectorResponse.Vector,
                parameters.ExpandedCandidateTopK,
                ct)
            .ConfigureAwait(false);
        EnsureRecordsAvailable(vectorRetrieval.Candidates, "未找到符合条件的素材。");

        var rerankCandidates = RerankCandidateSelector.Select(vectorRetrieval.Candidates, parameters);
        var rerankResponse = await RerankClient
            .RerankAsync(
                request.BackendBaseUrl,
                parameters.Query,
                rerankCandidates,
                rerankCandidates.Count,
                searchModels,
                ct)
            .ConfigureAwait(false);
        var scoredCandidates = ScoreFusionService.Score(rerankCandidates, BuildRerankScoreMap(rerankResponse));
        var aggregatedResults = SearchResultAggregator
            .Aggregate(scoredCandidates, parameters.CandidateTopK, parameters.FinalTopK)
            .ToArray();
        stopwatch.Stop();

        var response = new AssetSearchResponseDocument(
            Query: parameters.Query,
            CandidateTopK: parameters.CandidateTopK,
            FinalTopK: parameters.FinalTopK,
            AssetFormat: formatResolution.AssetFormat,
            AssetFormatMode: formatResolution.Mode,
            EmbeddingModel: queryVectorResponse.EmbeddingModel,
            RerankModel: rerankResponse.RerankModel,
            SearchStrategy: vectorRetrieval.SearchStrategy,
            TotalVectorRecordCount: records.Count,
            FilteredVectorRecordCount: filteredRecords.Count,
            ExpandedCandidateTopK: vectorRetrieval.EffectiveExpandedCandidateTopK,
            VectorCandidateCount: vectorRetrieval.Candidates.Count,
            RerankCandidateCount: rerankCandidates.Count,
            ReturnedCount: aggregatedResults.Length,
            ElapsedMs: stopwatch.Elapsed.TotalMilliseconds,
            EmbeddingTokenUsage: queryVectorResponse.TokenUsage,
            RerankTokenUsage: rerankResponse.TokenUsage,
            TotalTokenUsage: SumTokenUsage(queryVectorResponse.TokenUsage, rerankResponse.TokenUsage),
            Results: aggregatedResults);
        await AppendSearchUsageAsync(parameters.Query, searchModels, queryVectorResponse.TokenUsage, rerankResponse.TokenUsage, ct)
            .ConfigureAwait(false);
        LogCompletion(response, parameters.RerankTopK);
        return response;
    }

    private async Task AppendSearchUsageAsync(
        string query,
        SearchModelOptions searchModels,
        int? embeddingTokenUsage,
        int? rerankTokenUsage,
        CancellationToken ct)
    {
        // 检索与单个素材无关：asset_id 记 NULL，靠 operation/query 区分
        const string assetName = "(检索)";
        const string assetType = "检索";
        if (embeddingTokenUsage is { } embeddingTokens)
        {
            try
            {
                await DescriptionStore.AppendApiUsageAsync(
                    operation: "query",
                    mode: "live",
                    model: searchModels.EmbeddingModelKey,
                    assetId: null,
                    assetName: assetName,
                    assetType: assetType,
                    query: query,
                    inputTokens: embeddingTokens,
                    outputTokens: 0,
                    totalTokens: embeddingTokens,
                    estimatedCostCny: embeddingTokens / 1_000_000.0 * searchModels.EmbeddingPricePerMillion,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 用量统计失败不应中断检索主流程
                Log.Warning("检索用量统计落库失败（query）：{Message}", ex.Message);
            }
        }

        if (rerankTokenUsage is { } rerankTokens)
        {
            try
            {
                await DescriptionStore.AppendApiUsageAsync(
                    operation: "rerank",
                    mode: "live",
                    model: searchModels.RerankModel,
                    assetId: null,
                    assetName: assetName,
                    assetType: assetType,
                    query: query,
                    inputTokens: rerankTokens,
                    outputTokens: 0,
                    totalTokens: rerankTokens,
                    estimatedCostCny: rerankTokens / 1_000_000.0 * searchModels.RerankPricePerMillion,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 用量统计失败不应中断检索主流程
                Log.Warning("检索用量统计落库失败（rerank）：{Message}", ex.Message);
            }
        }
    }

    private static void EnsureRecordsAvailable<T>(IReadOnlyCollection<T> records, string message)
    {
        if (records.Count == 0)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static IReadOnlyDictionary<string, float> BuildRerankScoreMap(RerankResult response) =>
        response.Results
            .Where(result => !string.IsNullOrWhiteSpace(result.CandidateId))
            .GroupBy(result => result.CandidateId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last().RerankScore, StringComparer.Ordinal);

    private static int? SumTokenUsage(int? left, int? right) =>
        left is null && right is null ? null : (left ?? 0) + (right ?? 0);

    private static void LogCompletion(AssetSearchResponseDocument response, int rerankTopK)
    {
        Log.Information(
            "素材搜索完成: query={Query}, elapsedMs={ElapsedMs}, tokenUsage={TokenUsage}, candidateTopK={CandidateTopK}, expandedCandidateTopK={ExpandedCandidateTopK}, finalTopK={FinalTopK}, rerankTopK={RerankTopK}, vectorCandidates={VectorCandidates}, rerankCandidates={RerankCandidates}, returned={ReturnedCount}, assetFormatMode={AssetFormatMode}, assetFormat={AssetFormat}, embeddingModel={EmbeddingModel}, rerankModel={RerankModel}, searchStrategy={SearchStrategy}",
            response.Query,
            response.ElapsedMs,
            response.TotalTokenUsage,
            response.CandidateTopK,
            response.ExpandedCandidateTopK,
            response.FinalTopK,
            rerankTopK,
            response.VectorCandidateCount,
            response.RerankCandidateCount,
            response.ReturnedCount,
            response.AssetFormatMode,
            response.AssetFormat ?? "(all)",
            response.EmbeddingModel,
            response.RerankModel,
            response.SearchStrategy);
    }
}
