using Trader.Core.Bets;

namespace Trader.Core.Abstractions;

public interface IBetsService
{
    Task<BetsOverview> GetOverviewAsync(string userId, CancellationToken cancellationToken);

    Task<JournalResult<BetDto>> PlaceAsync(string userId, SaveBetRequest request, CancellationToken cancellationToken);

    Task<JournalResult<BetDto>> SettleAsync(string userId, long id, SettleBetRequest request, CancellationToken cancellationToken);

    Task<BetDeleteResult> DeleteAsync(string userId, long id, CancellationToken cancellationToken);

    Task<LimitsSaveResult> SaveLimitsAsync(string userId, BetLimits limits, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> PauseAsync(string userId, DateTimeOffset until, CancellationToken cancellationToken);

    Task<JournalResult<BetDto>> SetClosingOddsAsync(string userId, long id, ClosingOddsRequest request, CancellationToken cancellationToken);

    Task<JournalResult<TransferDto>> AddTransferAsync(string userId, SaveTransferRequest request, CancellationToken cancellationToken);

    Task<BetDeleteResult> DeleteTransferAsync(string userId, long id, CancellationToken cancellationToken);
}

public interface IEuroMillionsService
{
    Task<IReadOnlyList<EuroMillionsDrawDto>> ListAsync(CancellationToken cancellationToken);

    Task<EuroMillionsStatsDto> GetStatsAsync(CancellationToken cancellationToken);

    Task<DrawImportResult> ImportAsync(string text, CancellationToken cancellationToken);

    Task<DrawImportResult> AddAsync(AddDrawRequest request, CancellationToken cancellationToken);

    Task<DrawImportResult> AddManyAsync(IReadOnlyList<EuroMillionsDrawDto> draws, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(DateOnly date, CancellationToken cancellationToken);
}
