using System;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.ConsoleHost.AgentTools;
using AssetsLibrarySystem.Application.Services.BackendLauncher;
using AssetsLibrarySystem.Application.Services.Python;
using Autofac;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Serilog;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

internal static class McpHostRunner
{
    public static async Task<int> RunAsync(
        ILifetimeScope scope,
        string profile = "retrieval",
        CancellationToken ct = default)
    {
        var backend = scope.Resolve<IBackendLauncher>();

        try
        {
            if (backend is PythonEngineService pythonEngine)
            {
                pythonEngine.PrepareForStdioTransport();
            }

            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(options =>
            {
                options.LogToStandardErrorThreshold = LogLevel.Trace;
            });

            builder.Services.AddSingleton(scope.Resolve<AgentToolDispatcher>());
            builder.Services.AddSingleton<AssetLibraryMcpTools>();
            builder.Services.Configure<McpServerOptions>(options =>
            {
                options.ServerInstructions = AgentToolCatalog.ServerInstructions;
            });

            var mcpBuilder = builder.Services
                .AddMcpServer()
                .WithStdioServerTransport()
                .WithTools<AssetLibraryMcpTools>();

            if (string.Equals(profile, "media", StringComparison.OrdinalIgnoreCase))
            {
                builder.Services.AddSingleton(scope.Resolve<ClipExtractionService>());
                builder.Services.AddSingleton<AssetLibraryMediaMcpTools>();
                mcpBuilder.WithTools<AssetLibraryMediaMcpTools>();
            }

            using var host = builder.Build();
            Log.Information("MCP stdio 宿主已启动，profile={Profile}。", profile);
            await host.RunAsync(ct).ConfigureAwait(false);
            return 0;
        }
        finally
        {
            if (backend.IsRunning || backend is PythonEngineService)
            {
                await backend.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
