using System;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.Services.AssetLibrary;
using AssetsLibrarySystem.Application.Services.AssetSearch;
using AssetsLibrarySystem.Application.Services.BackendLauncher;
using Autofac;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Serilog;

namespace AssetsLibrarySystem.ConsoleHost.Mcp;

internal static class McpHostRunner
{
    public static async Task<int> RunAsync(ILifetimeScope scope, CancellationToken ct = default)
    {
        var backend = scope.Resolve<IBackendLauncher>();
        await backend.StartAsync(ct).ConfigureAwait(false);
        Log.Information("MCP 宿主已启动 Python 引擎，等待 stdio 协议。");

        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(options =>
            {
                options.LogToStandardErrorThreshold = LogLevel.Trace;
            });

            builder.Services.AddSingleton(scope.Resolve<IAssetSearchService>());
            builder.Services.AddSingleton(scope.Resolve<IAssetLibraryService>());
            builder.Services.AddSingleton(backend);
            builder.Services.AddSingleton<AssetLibraryMcpTools>();

            builder.Services
                .AddMcpServer()
                .WithStdioServerTransport()
                .WithTools<AssetLibraryMcpTools>();

            using var host = builder.Build();
            await host.RunAsync(ct).ConfigureAwait(false);
            return 0;
        }
        finally
        {
            await backend.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
