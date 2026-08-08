using System;
using System.IO;

namespace AssetsLibrarySystem.Application.Infrastructure;

internal static class RuntimePathHelper
{
    private const string DataRootEnvironmentVariable = "DATA_ROOT";

    public static string ResolveDataRoot()
    {
        var configuredPath = Environment.GetEnvironmentVariable(DataRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

#if DEBUG
        return Path.GetFullPath(Path.Combine(SharedDataPathHelper.GetRepositoryRoot(), "data"));
#else
        // Release 在仓库内运行时优先使用仓库 data（与 Debug 一致，避免读到空库）；
        // 独立部署（无 src/backend 标志）时 GetRepositoryRoot 回退到程序目录，行为不变
        var repositoryData = Path.GetFullPath(Path.Combine(SharedDataPathHelper.GetRepositoryRoot(), "data"));
        if (Directory.Exists(repositoryData))
        {
            return repositoryData;
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "data"));
#endif
    }

    public static string ResolveBackendWorkingDirectory()
    {
#if DEBUG
        return Path.GetFullPath(Path.Combine(SharedDataPathHelper.GetRepositoryRoot(), "src", "backend"));
#else
        return AppContext.BaseDirectory;
#endif
    }

    public static void ApplyEnvironmentOverrides(string dataRoot)
    {
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            Environment.SetEnvironmentVariable(DataRootEnvironmentVariable, Path.GetFullPath(dataRoot));
        }
    }
}
