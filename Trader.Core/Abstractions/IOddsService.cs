using Trader.Core.Bets;

namespace Trader.Core.Abstractions;

public interface IBetclicPage
{
    Task<string> GetHomeAsync(CancellationToken cancellationToken);
}

public interface IPlacardPage
{
    Task<IReadOnlyList<string>> GetRenderedPagesAsync(CancellationToken cancellationToken);
}

public interface IOddsService
{
    Task<OddsSnapshot> GetAsync(bool refresh, CancellationToken cancellationToken);

    Task<OddsSnapshot> RefreshPlacardAsync(bool force, CancellationToken cancellationToken);
}
