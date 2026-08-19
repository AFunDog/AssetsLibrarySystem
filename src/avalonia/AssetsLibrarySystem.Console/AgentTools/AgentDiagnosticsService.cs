using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.Application.Infrastructure;
using AssetsLibrarySystem.Application.Services.AssetLibrary;
using AssetsLibrarySystem.Application.Services.BackendLauncher;
using AssetsLibrarySystem.Application.Services.Python;

namespace AssetsLibrarySystem.ConsoleHost.AgentTools;

public sealed class AgentDiagnosticsService(
    IAssetLibraryService libraryService,
    IBackendLauncher backendLauncher)
{
    private IAssetLibraryService LibraryService { get; } = libraryService;
    private IBackendLauncher BackendLauncher { get; } = backendLauncher;

    public async Task<AgentDoctorResponse> DiagnoseAsync(CancellationToken ct = default)
    {
        var checks = new List<AgentDoctorCheck>();
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
        checks.Add(new AgentDoctorCheck("application", "pass", $"version={version}", Required: true));

        var dataRoot = Environment.GetEnvironmentVariable("DATA_ROOT");
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            dataRoot = Path.Combine(SharedDataPathHelper.GetRepositoryRoot(), "data");
        }

        var databasePath = Path.Combine(Path.GetFullPath(dataRoot), "asset_descriptions.db");
        checks.Add(new AgentDoctorCheck(
            "database",
            File.Exists(databasePath) ? "pass" : "fail",
            databasePath,
            Required: true));

        try
        {
            var libraries = await LibraryService.GetLibrariesAsync(ct).ConfigureAwait(false);
            checks.Add(new AgentDoctorCheck(
                "libraries",
                libraries.Count > 0 ? "pass" : "warning",
                $"count={libraries.Count}",
                Required: false));
        }
        catch (Exception ex)
        {
            checks.Add(new AgentDoctorCheck("libraries", "fail", ex.Message, Required: true));
        }

        if (BackendLauncher is PythonEngineService python)
        {
            checks.Add(new AgentDoctorCheck(
                "pythonRuntime",
                File.Exists(python.PythonDll) ? "pass" : "fail",
                python.PythonDll,
                Required: true));
            checks.Add(new AgentDoctorCheck(
                "backendSource",
                Directory.Exists(python.BackendSourcePath) ? "pass" : "fail",
                python.BackendSourcePath,
                Required: true));
        }
        else
        {
            checks.Add(new AgentDoctorCheck(
                "pythonRuntime",
                "warning",
                "当前后端未公开 Python 运行时路径。",
                Required: true));
        }

        var ffmpegPath = FindExecutable("ffmpeg.exe") ?? FindExecutable("ffmpeg");
        checks.Add(new AgentDoctorCheck(
            "ffmpeg",
            ffmpegPath is null ? "warning" : "pass",
            ffmpegPath ?? "未在 PATH 中找到；只读素材检索不受影响。",
            Required: false));
        checks.Add(new AgentDoctorCheck(
            "backendState",
            BackendLauncher.IsRunning ? "pass" : "info",
            BackendLauncher.IsRunning ? "running" : "notStarted (search 时按需启动)",
            Required: false));

        var requiredFailed = checks.Any(item => item.Required && item.Status == "fail");
        return new AgentDoctorResponse(
            AgentToolContract.SchemaVersion,
            requiredFailed ? "unavailable" : "ready",
            checks.ToArray());
    }

    private static string? FindExecutable(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception) when (directory.Length > 0)
            {
                // 忽略 PATH 中格式无效或当前进程无权读取的条目。
            }
        }

        return null;
    }
}

public sealed record AgentDoctorResponse(
    int SchemaVersion,
    string Status,
    AgentDoctorCheck[] Checks);

public sealed record AgentDoctorCheck(
    string Name,
    string Status,
    string Message,
    bool Required);
