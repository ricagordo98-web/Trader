using Trader.Core.Accounts;

namespace Trader.Core.Abstractions;

public interface IAccountService
{
    Task<IReadOnlyList<TradingAccountDto>> ListAsync(string userId, bool includeArchived, CancellationToken cancellationToken);

    Task<JournalResult<TradingAccountDto>> CreateAsync(string userId, SaveTradingAccountRequest request, CancellationToken cancellationToken);

    Task<JournalResult<TradingAccountDto>> UpdateAsync(string userId, long id, SaveTradingAccountRequest request, CancellationToken cancellationToken);

    Task<bool> SetArchivedAsync(string userId, long id, bool archived, CancellationToken cancellationToken);

    Task<IReadOnlyList<TradingAccountDto>> CreateSuggestedAsync(string userId, CancellationToken cancellationToken);
}
