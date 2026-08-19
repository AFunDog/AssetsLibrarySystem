using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.AssetLibrary;
using AssetsLibrarySystem.Application.Services.AssetSearch;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class AgentToolDispatcherTests
{
    [Fact]
    public async Task SearchAssetsAsync_WhenResultMetadataCannotBeRead_ReturnsStructuredInternalError()
    {
        var dispatcher = new AgentToolDispatcher(
            new StubAssetSearchService { Response = CreateEmptySearchResponse() },
            new StubAssetLibraryService
            {
                Libraries = [],
                Failure = new InvalidOperationException("database locked")
            },
            new StubAgentBackendReadiness());

        var response = await dispatcher.SearchAssetsAsync(new SearchAssetsRequest("背景"));

        Assert.False(response.Ok);
        Assert.Equal("internal_error", response.Error?.Code);
        Assert.True(response.Error?.Retryable);
    }

    [Fact]
    public async Task ListLibrariesAsync_WhenDatabaseFails_ReturnsStructuredInternalError()
    {
        var dispatcher = new AgentToolDispatcher(
            new StubAssetSearchService { Response = CreateEmptySearchResponse() },
            new StubAssetLibraryService
            {
                Libraries = [],
                Failure = new InvalidOperationException("database locked")
            },
            new StubAgentBackendReadiness());

        var response = await dispatcher.ListLibrariesAsync();

        Assert.False(response.Ok);
        Assert.Null(response.Data);
        Assert.Equal("internal_error", response.Error?.Code);
        Assert.True(response.Error?.Retryable);
        Assert.DoesNotContain("locked", response.Error?.Message);
    }

    [Fact]
    public async Task SearchAssetsAsync_WithUnsupportedFormat_ReturnsInvalidArguments()
    {
        var search = new StubAssetSearchService { Response = CreateEmptySearchResponse() };
        var readiness = new StubAgentBackendReadiness();
        var dispatcher = new AgentToolDispatcher(
            search,
            new StubAssetLibraryService { Libraries = [] },
            readiness);

        var response = await dispatcher.SearchAssetsAsync(new SearchAssetsRequest("背景", "模型"));

        Assert.False(response.Ok);
        Assert.Equal("invalid_arguments", response.Error?.Code);
        Assert.Equal(0, readiness.EnsureReadyCallCount);
        Assert.Equal(0, search.SearchCallCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public async Task SearchAssetsAsync_WithOutOfRangeTopK_ReturnsInvalidArguments(int topK)
    {
        var search = new StubAssetSearchService { Response = CreateEmptySearchResponse() };
        var readiness = new StubAgentBackendReadiness();
        var dispatcher = new AgentToolDispatcher(
            search,
            new StubAssetLibraryService { Libraries = [] },
            readiness);

        var response = await dispatcher.SearchAssetsAsync(new SearchAssetsRequest("背景", TopK: topK));

        Assert.False(response.Ok);
        Assert.Equal("invalid_arguments", response.Error?.Code);
        Assert.Equal(0, readiness.EnsureReadyCallCount);
        Assert.Equal(0, search.SearchCallCount);
    }

    [Fact]
    public async Task SearchAssetsAsync_WhenBackendCannotStart_ReturnsStructuredFailure()
    {
        var readiness = new StubAgentBackendReadiness
        {
            Failure = new InvalidOperationException("Python DLL 不存在")
        };
        var dispatcher = new AgentToolDispatcher(
            new StubAssetSearchService { Response = CreateEmptySearchResponse() },
            new StubAssetLibraryService { Libraries = [] },
            readiness);

        var response = await dispatcher.SearchAssetsAsync(new SearchAssetsRequest("蓝天背景"));

        Assert.False(response.Ok);
        Assert.Null(response.Data);
        Assert.Equal("backend_unavailable", response.Error?.Code);
        Assert.True(response.Error?.Retryable);
        Assert.DoesNotContain("DLL", response.Error?.Message);
    }

    [Fact]
    public async Task ListLibrariesAsync_ReturnsStructuredLibrarySummaryWithoutStartingBackend()
    {
        var readiness = new StubAgentBackendReadiness();
        var dispatcher = new AgentToolDispatcher(
            new StubAssetSearchService { Response = CreateEmptySearchResponse() },
            new StubAssetLibraryService
            {
                Libraries =
                [
                    new LibraryWorkspace(9, "剪辑", @"D:\clips", "", "", 12, LibraryKind.Clip)
                ]
            },
            readiness);

        var response = await dispatcher.ListLibrariesAsync();

        Assert.True(response.Ok);
        Assert.Null(response.Error);
        var library = Assert.Single(response.Data!.Libraries);
        Assert.Equal(9, library.Id);
        Assert.Equal("clip", library.Kind);
        Assert.Equal(12, library.AssetCount);
        Assert.Equal(0, readiness.EnsureReadyCallCount);
    }

    [Fact]
    public async Task SearchAssetsAsync_WithBlankQuery_ReturnsInvalidArgumentsWithoutStartingBackend()
    {
        var search = new StubAssetSearchService
        {
            Response = CreateEmptySearchResponse()
        };
        var readiness = new StubAgentBackendReadiness();
        var dispatcher = new AgentToolDispatcher(
            search,
            new StubAssetLibraryService { Libraries = [] },
            readiness);

        var response = await dispatcher.SearchAssetsAsync(new SearchAssetsRequest("   "));

        Assert.False(response.Ok);
        Assert.Null(response.Data);
        Assert.Equal("invalid_arguments", response.Error?.Code);
        Assert.False(response.Error?.Retryable);
        Assert.Equal(0, readiness.EnsureReadyCallCount);
        Assert.Equal(0, search.SearchCallCount);
    }

    [Fact]
    public async Task SearchAssetsAsync_ReturnsStructuredMaterialCandidates()
    {
        var search = new StubAssetSearchService
        {
            Response = new AssetSearchResponseDocument(
                Query: "黄昏房间背景",
                CandidateTopK: 20,
                FinalTopK: 5,
                AssetFormat: "图片",
                AssetFormatMode: "filter",
                EmbeddingModel: "embedding-test",
                RerankModel: "rerank-test",
                SearchStrategy: "hybrid",
                TotalVectorRecordCount: 12,
                FilteredVectorRecordCount: 7,
                ExpandedCandidateTopK: 80,
                VectorCandidateCount: 7,
                RerankCandidateCount: 7,
                ReturnedCount: 1,
                ElapsedMs: 12.5,
                EmbeddingTokenUsage: null,
                RerankTokenUsage: null,
                TotalTokenUsage: null,
                Results:
                [
                    new AssetSearchDocument(
                        assetUid: "asset-1",
                        assetName: "room.png",
                        assetType: "图片",
                        currentPath: @"C:\library\room.png",
                        description: "黄昏时的室内房间",
                        generatedAt: null,
                        embeddingSimilarity: 0.8f,
                        vectorDistance: 0.2f,
                        rerankScore: 0.9f)
                    {
                        OpenPath = @"C:\library\room_4x.png",
                        CombinedScore = 0.85f,
                        SegmentIndex = 2,
                        StartTime = 12,
                        EndTime = 18,
                        FileVariants =
                        [
                            new SearchAssetFileVariant { Path = @"C:\library\room.png", ScaleX = 1 },
                            new SearchAssetFileVariant { Path = @"C:\library\room_4x.png", ScaleX = 4 }
                        ]
                    }
                ])
        };
        var libraries = new StubAssetLibraryService
        {
            Libraries =
            [
                new LibraryWorkspace(7, "背景", @"C:\library", string.Empty, string.Empty, 3)
            ]
        };
        var readiness = new StubAgentBackendReadiness();
        var dispatcher = new AgentToolDispatcher(search, libraries, readiness);

        var response = await dispatcher.SearchAssetsAsync(
            new SearchAssetsRequest("黄昏房间背景", "图片", 5));

        Assert.True(response.Ok);
        Assert.Null(response.Error);
        Assert.Equal(1, response.SchemaVersion);
        Assert.NotNull(response.Data);
        var result = Assert.Single(response.Data.Results);
        Assert.Equal("asset-1", result.AssetId);
        Assert.Equal(7, result.LibraryId);
        Assert.Equal(@"C:\library\room_4x.png", result.OpenPath);
        Assert.Equal(0.85f, result.Score);
        Assert.Equal(2, result.Segment?.Index);
        Assert.Equal(4, result.Variants[1].ScaleX);
        Assert.Equal(1, readiness.EnsureReadyCallCount);
        Assert.Equal(5, search.FinalTopK);
    }

    private sealed class StubAgentBackendReadiness : IAgentBackendReadiness
    {
        public string BaseUrl => "in-process";

        public Exception? Failure { get; init; }

        public int EnsureReadyCallCount { get; private set; }

        public Task EnsureReadyAsync(CancellationToken ct = default)
        {
            EnsureReadyCallCount++;
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    private sealed class StubAssetSearchService : IAssetSearchService
    {
        public required AssetSearchResponseDocument Response { get; init; }
        public int FinalTopK { get; private set; }
        public int SearchCallCount { get; private set; }

        public Task<AssetSearchResponseDocument> SearchAsync(
            string backendBaseUrl,
            string query,
            int candidateTopK = 20,
            int finalTopK = 5,
            string? assetFormat = null,
            int expandedCandidateTopK = 160,
            int rerankTopK = 50,
            CancellationToken ct = default)
        {
            SearchCallCount++;
            FinalTopK = finalTopK;
            return Task.FromResult(Response);
        }

        public Task<AssetReindexResponseDocument> ReindexAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private static AssetSearchResponseDocument CreateEmptySearchResponse() => new(
        Query: string.Empty,
        CandidateTopK: 20,
        FinalTopK: 5,
        AssetFormat: null,
        AssetFormatMode: "all",
        EmbeddingModel: "embedding-test",
        RerankModel: "rerank-test",
        SearchStrategy: "hybrid",
        TotalVectorRecordCount: 0,
        FilteredVectorRecordCount: 0,
        ExpandedCandidateTopK: 80,
        VectorCandidateCount: 0,
        RerankCandidateCount: 0,
        ReturnedCount: 0,
        ElapsedMs: 0,
        EmbeddingTokenUsage: null,
        RerankTokenUsage: null,
        TotalTokenUsage: null,
        Results: []);

    private sealed class StubAssetLibraryService : IAssetLibraryService
    {
        public required IReadOnlyList<LibraryWorkspace> Libraries { get; init; }

        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<LibraryWorkspace>> GetLibrariesAsync(CancellationToken ct = default) =>
            Failure is null ? Task.FromResult(Libraries) : Task.FromException<IReadOnlyList<LibraryWorkspace>>(Failure);

        public Task<LibraryWorkspace> AddLibraryAsync(string folderPath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<LibraryWorkspace> AddLibraryAsync(
            string folderPath,
            LibraryKind kind,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ManagedAssetRecord>> ScanLibraryAsync(
            LibraryWorkspace library,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteLibraryAsync(long libraryId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateLibraryAsync(long libraryId, string newName, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAssetAsync(long assetId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAssetTagsAsync(long assetId, string[] tags, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAssetNameAsync(long assetId, string newName, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAssetTypeAsync(long assetId, string newType, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
