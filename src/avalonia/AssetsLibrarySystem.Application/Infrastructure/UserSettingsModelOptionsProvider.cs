using System;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace AssetsLibrarySystem.Application.Infrastructure;

/// <summary>
/// 从用户设置文件（data/user-settings.json）读取检索模型配置的 provider。
/// Console 与 Avalonia 共用同一份用户设置，避免两边 embedding 模型/维度不一致
/// （如设置页切到 2048d 而 Console 仍用 appsettings 默认 1024d），
/// 导致“旧模型下无向量、检索报未找到素材”的断层。
/// 读取优先级与 Avalonia 的 UserSettingsService 一致：DashScopeEmbedding 子对象 &gt; 顶层字段 &gt; 配置/默认。
/// </summary>
public sealed class UserSettingsModelOptionsProvider : ISearchModelOptionsProvider
{
    private const string DashScopeProvider = "dashscope";
    private const double DefaultEmbeddingPricePerMillion = 0.7;
    private const double DefaultRerankPricePerMillion = 0.2;

    private readonly IConfiguration _configuration;
    private readonly string _settingsPath;

    public UserSettingsModelOptionsProvider(IConfiguration configuration)
    {
        _configuration = configuration;
        _settingsPath = ResolveSettingsPath(configuration);
    }

    public string SettingsPath => _settingsPath;

    public SearchModelOptions Current
    {
        get
        {
            var (model, dimensions, rerankModel) = TryReadModelSettings();
            return new SearchModelOptions(
                DashScopeProvider,
                model,
                dimensions,
                DashScopeProvider,
                rerankModel,
                DefaultEmbeddingPricePerMillion,
                DefaultRerankPricePerMillion);
        }
    }

    private static string ResolveSettingsPath(IConfiguration configuration)
    {
        var dataRoot = configuration["Runtime:DataRoot"];
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            return Path.Combine(Path.GetFullPath(dataRoot), "user-settings.json");
        }

        return Path.Combine(AppContext.BaseDirectory, "data", "user-settings.json");
    }

    private (string Model, int Dimensions, string RerankModel) TryReadModelSettings()
    {
        // 回退基准：appsettings.json / 内置默认
        var fallback = SearchModelOptions.FromConfiguration(_configuration);

        try
        {
            if (!File.Exists(_settingsPath))
            {
                return (fallback.EmbeddingModel, fallback.EmbeddingDimensions, fallback.RerankModel);
            }

            using var document = JsonDocument.Parse(File.ReadAllText(_settingsPath));
            var root = document.RootElement;

            var embeddingModel = ReadString(root, "EmbeddingModel");
            var embeddingDimensions = ReadInt(root, "EmbeddingDimensions");
            var rerankModel = ReadString(root, "RerankModel");

            // DashScopeEmbedding 子对象优先（与 UserSettingsService.NormalizeEmbeddingSettings 一致）
            if (root.TryGetProperty("DashScopeEmbedding", out var dashScopeEmbedding)
                && dashScopeEmbedding.ValueKind == JsonValueKind.Object)
            {
                embeddingModel = ReadString(dashScopeEmbedding, "Model") ?? embeddingModel;
                embeddingDimensions = ReadInt(dashScopeEmbedding, "Dimensions") ?? embeddingDimensions;
            }

            return (
                string.IsNullOrWhiteSpace(embeddingModel) ? fallback.EmbeddingModel : embeddingModel.Trim(),
                SearchModelOptions.NormalizeEmbeddingDimensions(embeddingDimensions ?? fallback.EmbeddingDimensions),
                string.IsNullOrWhiteSpace(rerankModel) ? fallback.RerankModel : rerankModel.Trim());
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            Serilog.Log.Warning(
                "读取用户设置失败，使用配置默认: path={SettingsPath}, error={Message}",
                _settingsPath,
                ex.Message);
            return (fallback.EmbeddingModel, fallback.EmbeddingDimensions, fallback.RerankModel);
        }
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int? ReadInt(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : null;
    }
}
