using Trader.Core.Bets;

namespace Trader.Core.Abstractions;

public interface IFootballResults
{
    bool Configured { get; }

    string? Note { get; }

    IReadOnlyList<FootballFixture> Fixtures { get; }

    TeamRatings Ratings { get; }

    Task RefreshAsync(CancellationToken cancellationToken);
}

public interface IFootballNews
{
    IReadOnlyList<FootballHeadline> Headlines { get; }

    Task RefreshAsync(CancellationToken cancellationToken);
}

public interface INewsForecaster
{
    bool Enabled { get; }

    bool HasNewHeadlines(ForecastMatch match);

    Task<NewsForecast?> PredictAsync(ForecastMatch match, CancellationToken cancellationToken);
}

public interface IReferenceOdds
{
    bool Configured { get; }

    string? Note { get; }

    int? CreditsLeft { get; }

    DateTimeOffset? UpdatedAt { get; }

    IReadOnlyList<ReferencePrice> Prices { get; }

    IReadOnlyList<string> Due(IEnumerable<ForecastMatch> upcoming);

    Task RefreshAsync(IReadOnlyList<string> sports, CancellationToken cancellationToken);
}

public interface IForecastService
{
    Task<ForecastOverview> GetAsync(string userId, bool refresh, bool includePlacard, CancellationToken cancellationToken);

    Task<OddsSnapshot> CaptureAsync(bool refresh, bool includePlacard, CancellationToken cancellationToken);

    Task ForecastFromNewsAsync(CancellationToken cancellationToken);

    Task<string?> SaveMineAsync(string userId, long matchId, SaveForecastRequest request, CancellationToken cancellationToken);

    Task<string?> SaveResultAsync(long matchId, SaveMatchResultRequest request, CancellationToken cancellationToken);
}
