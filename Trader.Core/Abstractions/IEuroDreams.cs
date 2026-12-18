using Trader.Core.Bets;

namespace Trader.Core.Abstractions;

public interface IEuroDreamsArchive
{
    Task<string> GetYearHtmlAsync(int year, CancellationToken cancellationToken);
}

public interface IEuroDreamsService
{
    Task<IReadOnlyList<EuroDreamsDrawDto>> ListAsync(CancellationToken cancellationToken);

    Task<EuroDreamsStatsDto> GetStatsAsync(CancellationToken cancellationToken);

    Task<DrawImportResult> AddManyAsync(IReadOnlyList<EuroDreamsDrawDto> draws, CancellationToken cancellationToken);
}
