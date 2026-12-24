using Trader.Core.Bets;

namespace Trader.Core.Abstractions;

public interface IMatchStatsFeed
{
    bool Configured { get; }

    string? Note { get; }

    IReadOnlyList<(int Id, string Name)> Leagues { get; }

    Task<IReadOnlyDictionary<int, StatLeague>> ModelsAsync(CancellationToken cancellationToken);

    Task RefreshAsync(CancellationToken cancellationToken);
}

public interface IMatchStatsService
{
    Task<StatOverview> GetAsync(string userId, CancellationToken cancellationToken);

    Task<StatMatchDetail?> GetMatchAsync(string userId, long matchId, CancellationToken cancellationToken);

    Task<string?> SaveBetAsync(string userId, long matchId, SaveStatBetRequest request, CancellationToken cancellationToken);

    Task<string?> DeleteBetAsync(string userId, long betId, CancellationToken cancellationToken);

    Task StoreForecastsAsync(CancellationToken cancellationToken);
}
