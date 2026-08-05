using System;
using System.IO;
using AssetsLibrarySystem.Application.Infrastructure;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

/// <summary>
/// Console 与 Avalonia 共用 data/user-settings.json 的模型配置：
/// 设置页切换 embedding 模型/维度后，Console 检索必须使用同一模型。
/// </summary>
public sealed class UserSettingsModelOptionsProviderTests : IDisposable
{
    private readonly string _tempDir;

    public UserSettingsModelOptionsProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "als-user-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // 忽略清理失败（Windows 文件句柄未释放）
        }
    }

    private static IConfiguration CreateConfiguration(string dataRoot)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Runtime:DataRoot"] = dataRoot,
            })
            .Build();
    }

    private void WriteSettings(string json)
    {
        File.WriteAllText(Path.Combine(_tempDir, "user-settings.json"), json);
    }

    [Fact]
    public void Current_读取用户设置中的维度与Avalonia一致()
    {
        WriteSettings("""
            {
              "EmbeddingProvider": "dashscope",
              "EmbeddingModel": "text-embedding-v4",
              "EmbeddingDimensions": 2048,
              "RerankModel": "qwen3-rerank"
            }
            """);

        var provider = new UserSettingsModelOptionsProvider(CreateConfiguration(_tempDir));
        var options = provider.Current;

        Assert.Equal("text-embedding-v4@2048d", options.EmbeddingModelKey);
        Assert.Equal("qwen3-rerank", options.RerankModel);
    }

    [Fact]
    public void Current_DashScopeEmbedding子对象优先于顶层字段()
    {
        WriteSettings("""
            {
              "EmbeddingModel": "text-embedding-v4",
              "EmbeddingDimensions": 1024,
              "DashScopeEmbedding": { "Model": "text-embedding-v4", "Dimensions": 2048 }
            }
            """);

        var provider = new UserSettingsModelOptionsProvider(CreateConfiguration(_tempDir));
        Assert.Equal("text-embedding-v4@2048d", provider.Current.EmbeddingModelKey);
    }

    [Fact]
    public void Current_设置文件不存在时回退配置默认()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Runtime:DataRoot"] = _tempDir,
                ["SearchModels:EmbeddingModel"] = "text-embedding-v4",
                ["SearchModels:EmbeddingDimensions"] = "1024",
            })
            .Build();

        var provider = new UserSettingsModelOptionsProvider(configuration);
        Assert.Equal("text-embedding-v4@1024d", provider.Current.EmbeddingModelKey);
    }

    [Fact]
    public void Current_设置文件损坏时回退配置默认不抛异常()
    {
        WriteSettings("{ 这不是合法 JSON");

        var provider = new UserSettingsModelOptionsProvider(CreateConfiguration(_tempDir));
        var options = provider.Current;

        Assert.False(string.IsNullOrWhiteSpace(options.EmbeddingModelKey));
    }
}
