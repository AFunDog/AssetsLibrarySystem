using System;
using System.IO;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.DependencyInjection;
using AssetsLibrarySystem.Application.Infrastructure;
using AssetsLibrarySystem.ConsoleHost.DependencyInjection;
using Autofac;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace AssetsLibrarySystem.ConsoleHost;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var mcpMode = args.Length > 0 && string.Equals(args[0], "mcp", StringComparison.OrdinalIgnoreCase);
        ConfigureLogger(mcpMode);

        try
        {
            var builder = new ContainerBuilder();
            builder.RegisterInstance(ApplicationConfigurationFactory.CreateConfiguration())
                .As<IConfiguration>()
                .SingleInstance();
            builder.RegisterModule<ApplicationModule>();
            builder.RegisterModule<ConsoleHostModule>();

            var container = builder.Build();
            using var scope = container;
            if (mcpMode)
            {
                var profile = GetOptionValue(args, "--profile") ?? "retrieval";
                if (!string.Equals(profile, "retrieval", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(profile, "media", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("MCP profile 必须是 retrieval 或 media。");
                    return 2;
                }

                return await Mcp.McpHostRunner.RunAsync(scope, profile);
            }

            var runner = scope.Resolve<ConsoleCommandRunner>();
            return await runner.RunAsync(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "控制台执行失败");
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static string? GetOptionValue(string[] args, string option)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], option, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    private static void ConfigureLogger(bool mcpMode)
    {
        var baseDir = AppContext.BaseDirectory;
        var loggerConfig = new ConfigurationBuilder()
            .SetBasePath(baseDir)
            .AddJsonFile(Path.Combine(baseDir, "serilog.json"), optional: true, reloadOnChange: false)
            .AddEnvironmentVariables(prefix: "ALS_")
            .Build();

        if (mcpMode)
        {
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.Console(standardErrorFromLevel: Serilog.Events.LogEventLevel.Verbose)
                .CreateLogger();
            return;
        }

        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(loggerConfig)
            .CreateLogger();
    }
}
