using System;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.Services.BackendLauncher;

namespace AssetsLibrarySystem.Application.AgentTools;

public sealed class AgentBackendReadiness(IBackendLauncher backendLauncher) : IAgentBackendReadiness
{
    private readonly Lock _sync = new();
    private Task? _startupTask;

    private IBackendLauncher BackendLauncher { get; } = backendLauncher;

    public string BaseUrl => BackendLauncher.BaseUrl;

    public async Task EnsureReadyAsync(CancellationToken ct = default)
    {
        if (BackendLauncher.IsRunning)
        {
            return;
        }

        Task startupTask;
        lock (_sync)
        {
            if (_startupTask is { IsCompletedSuccessfully: true } && !BackendLauncher.IsRunning)
            {
                _startupTask = null;
            }

            _startupTask ??= StartBackendAsync();
            startupTask = _startupTask;
        }

        try
        {
            await startupTask.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !startupTask.IsCompleted)
        {
            // 只取消当前等待者；共享启动仍在进行，不能让下一次调用重复初始化 Python.NET。
            throw;
        }
        catch
        {
            lock (_sync)
            {
                if (ReferenceEquals(_startupTask, startupTask))
                {
                    _startupTask = null;
                }
            }

            throw;
        }
    }

    private Task StartBackendAsync() => Task.Factory.StartNew(
            () => BackendLauncher.StartAsync(CancellationToken.None),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)
        .Unwrap();
}
