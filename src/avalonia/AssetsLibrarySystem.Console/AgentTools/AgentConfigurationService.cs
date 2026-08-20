using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.Application.Infrastructure;

namespace AssetsLibrarySystem.ConsoleHost.AgentTools;

public sealed class AgentConfigurationService
{
    public AgentConfigurationResult Generate(string client, string profile)
    {
        profile = profile.Trim().ToLowerInvariant();
        if (profile is not ("retrieval" or "media"))
        {
            throw new ArgumentException("profile 必须是 retrieval 或 media。", nameof(profile));
        }

        var assemblyPath = typeof(ConsoleCommandRunner).Assembly.Location;
        var repositoryRoot = SharedDataPathHelper.GetRepositoryRoot();
        var dataRoot = Environment.GetEnvironmentVariable("DATA_ROOT");
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            dataRoot = Path.Combine(repositoryRoot, "data");
        }

        return client.Trim().ToLowerInvariant() switch
        {
            "codex" => new AgentConfigurationResult(
                "toml",
                GenerateCodexToml(assemblyPath, repositoryRoot, Path.GetFullPath(dataRoot), profile)),
            "generic" or "cursor" or "claude-desktop" => new AgentConfigurationResult(
                "json",
                GenerateMcpServersJson(assemblyPath, Path.GetFullPath(dataRoot), profile)),
            _ => throw new ArgumentException(
                "client 必须是 generic、cursor、claude-desktop 或 codex。",
                nameof(client))
        };
    }

    private static string GenerateCodexToml(
        string assemblyPath,
        string repositoryRoot,
        string dataRoot,
        string profile) =>
        $"""
        [mcp_servers.assets_library_system]
        command = "dotnet"
        args = [{Quote(assemblyPath)}, "mcp", "--profile", {Quote(profile)}]
        cwd = {Quote(repositoryRoot)}
        startup_timeout_sec = 10
        tool_timeout_sec = 120
        default_tools_approval_mode = "writes"

        [mcp_servers.assets_library_system.env]
        DATA_ROOT = {Quote(dataRoot)}
        """;

    private static string GenerateMcpServersJson(
        string assemblyPath,
        string dataRoot,
        string profile)
    {
        var document = new
        {
            mcpServers = new
            {
                assets_library_system = new
                {
                    command = "dotnet",
                    args = new[] { assemblyPath, "mcp", "--profile", profile },
                    env = new Dictionary<string, string>
                    {
                        ["DATA_ROOT"] = dataRoot
                    }
                }
            }
        };
        var options = new JsonSerializerOptions(AgentToolJson.Options) { WriteIndented = true };
        return JsonSerializer.Serialize(document, options);
    }

    private static string Quote(string value) => JsonSerializer.Serialize(value);
}

public sealed record AgentConfigurationResult(
    string Format,
    string Content);
