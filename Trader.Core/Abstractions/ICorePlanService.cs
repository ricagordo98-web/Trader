using Trader.Core.LongTerm;

namespace Trader.Core.Abstractions;

public interface ICorePlanService
{
    Task<CorePlan> GetAsync(string userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> SaveAsync(string userId, CorePlan plan, CancellationToken cancellationToken);
}
