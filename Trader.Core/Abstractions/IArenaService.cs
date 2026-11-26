using Trader.Core.Arena;

namespace Trader.Core.Abstractions;

public interface IArenaService
{
    Task<ArenaLiveOverview> GetLiveAsync(CancellationToken cancellationToken);

    Task RunLiveCycleAsync(bool force, CancellationToken cancellationToken);

    Task RunHistoryAsync(CancellationToken cancellationToken);

    Task<ArenaHistoryResult?> GetLastHistoryAsync(CancellationToken cancellationToken);
}

public interface IArenaLlm
{
    bool IsEnabled { get; }

    string Name { get; }

    Task<string?> CompleteJsonAsync(string system, string prompt, CancellationToken cancellationToken);
}
