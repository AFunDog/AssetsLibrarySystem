using AssetsLibrarySystem.Application.AgentTools;
using AssetsLibrarySystem.Application.Services.BackendLauncher;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class AgentBackendReadinessTests
{
    [Fact]
    public async Task EnsureReadyAsync_AfterBackendStops_StartsItAgain()
    {
        var backend = new RestartableBackendLauncher();
        var readiness = new AgentBackendReadiness(backend);

        await readiness.EnsureReadyAsync();
        await backend.StopAsync();
        await readiness.EnsureReadyAsync();

        Assert.Equal(2, backend.StartCallCount);
    }

    [Fact]
    public async Task EnsureReadyAsync_CancelledWaiterDoesNotStartSecondBackend()
    {
        var backend = new GatedBackendLauncher();
        var readiness = new AgentBackendReadiness(backend);
        using var cancelled = new CancellationTokenSource();

        var first = readiness.EnsureReadyAsync(cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        var second = readiness.EnsureReadyAsync();
        await backend.StartEntered.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, backend.StartCallCount);
        backend.CompleteStartup();
        await second;

        Assert.Equal(1, backend.StartCallCount);
    }

    [Fact]
    public async Task EnsureReadyAsync_ConcurrentFirstCallsShareOneStartup()
    {
        var backend = new GatedBackendLauncher();
        var readiness = new AgentBackendReadiness(backend);

        var calls = Enumerable.Range(0, 10)
            .Select(_ => readiness.EnsureReadyAsync())
            .ToArray();

        await backend.StartEntered.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, backend.StartCallCount);
        backend.CompleteStartup();
        await Task.WhenAll(calls);

        Assert.Equal(1, backend.StartCallCount);
    }

    [Fact]
    public async Task EnsureReadyAsync_WhenLauncherBlocksBeforeReturning_DoesNotBlockCaller()
    {
        var backend = new SynchronouslyBlockingBackendLauncher();
        var readiness = new AgentBackendReadiness(backend);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var startup = readiness.EnsureReadyAsync();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromMilliseconds(250),
            $"EnsureReadyAsync 同步阻塞了调用线程 {stopwatch.ElapsedMilliseconds}ms。");
        await startup;
        Assert.True(backend.IsRunning);
    }

    private sealed class GatedBackendLauncher : IBackendLauncher
    {
        private readonly TaskCompletionSource _startEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _startup = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int StartCallCount { get; private set; }
        public bool IsRunning { get; private set; }
        public string BaseUrl => "in-process";
        public Task StartEntered => _startEntered.Task;

        public async Task StartAsync(CancellationToken ct = default)
        {
            StartCallCount++;
            _startEntered.TrySetResult();
            await _startup.Task.WaitAsync(ct);
            IsRunning = true;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            IsRunning = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void CompleteStartup() => _startup.SetResult();
    }

    private sealed class RestartableBackendLauncher : IBackendLauncher
    {
        public int StartCallCount { get; private set; }
        public bool IsRunning { get; private set; }
        public string BaseUrl => "in-process";

        public Task StartAsync(CancellationToken ct = default)
        {
            StartCallCount++;
            IsRunning = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            IsRunning = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SynchronouslyBlockingBackendLauncher : IBackendLauncher
    {
        public bool IsRunning { get; private set; }
        public string BaseUrl => "in-process";

        public Task StartAsync(CancellationToken ct = default)
        {
            Thread.Sleep(500);
            IsRunning = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            IsRunning = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
