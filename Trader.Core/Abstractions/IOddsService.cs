using Trader.Core.Bets;

namespace Trader.Core.Abstractions;

public interface IBetclicPage
{
    Task<string> GetHomeAsync(CancellationToken cancellationToken);
}

public interface IOddsService
{
    Task<OddsSnapshot> GetAsync(bool refresh, CancellationToken cancellationToken);
}
