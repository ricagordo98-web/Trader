using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Trader.Core.Abstractions;
using Trader.Core.Arena;

namespace Trader.Infrastructure.Arena;

public sealed class ArenaJobs(IServiceScopeFactory scopeFactory, ILogger<ArenaJobs> logger)
{
    private int _live;
    private int _history;
    private string? _lastError;

    public ArenaJobStatus Status => new(Volatile.Read(ref _live) == 1, Volatile.Read(ref _history) == 1, _lastError);

    public bool TryStartLive(bool force) => TryStart(ref _live, (service, token) => service.RunLiveCycleAsync(force, token), "Arena live cycle");

    public bool TryStartHistory() => TryStart(ref _history, (service, token) => service.RunHistoryAsync(token), "Arena history");

    public async Task RunLiveAsync(bool force, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _live, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await RunAsync((service, token) => service.RunLiveCycleAsync(force, token), "Arena live cycle", cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _live, 0);
        }
    }

    private bool TryStart(ref int flag, Func<IArenaService, CancellationToken, Task> work, string name)
    {
        if (Interlocked.CompareExchange(ref flag, 1, 0) != 0)
        {
            return false;
        }

        bool isLive = name == "Arena live cycle";

        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(work, name, CancellationToken.None);
            }
            finally
            {
                if (isLive)
                {
                    Volatile.Write(ref _live, 0);
                }
                else
                {
                    Volatile.Write(ref _history, 0);
                }
            }
        });

        return true;
    }

    private async Task RunAsync(Func<IArenaService, CancellationToken, Task> work, string name, CancellationToken cancellationToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            await work(scope.ServiceProvider.GetRequiredService<IArenaService>(), cancellationToken);
            _lastError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{Job} failed", name);
            _lastError = $"Falhou: {ex.Message}";
        }
    }
}
