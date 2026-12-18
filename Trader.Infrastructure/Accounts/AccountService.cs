using Microsoft.EntityFrameworkCore;
using Trader.Core.Abstractions;
using Trader.Core.Accounts;
using Trader.Core.Journal;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Accounts;

public sealed class AccountService(TraderDbContext dbContext, IJournalService journal, TimeProvider timeProvider) : IAccountService
{
    public async Task<IReadOnlyList<TradingAccountDto>> ListAsync(string userId, bool includeArchived, CancellationToken cancellationToken)
    {
        List<TradingAccount> accounts = await dbContext.TradingAccounts
            .AsNoTracking()
            .Where(a => a.UserId == userId && (includeArchived || !a.Archived))
            .OrderBy(a => a.Archived)
            .ThenBy(a => a.Purpose)
            .ThenBy(a => a.Name)
            .ToListAsync(cancellationToken);

        if (accounts.Count == 0)
        {
            return [];
        }

        IReadOnlyList<JournalTradeDto> trades = await journal.ListAsync(userId, null, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        return accounts.Select(a => ToDto(a, AccountCalculator.Summarize(a, trades, now, TimeZoneInfo.Local))).ToList();
    }

    public async Task<JournalResult<TradingAccountDto>> CreateAsync(string userId, SaveTradingAccountRequest request, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> errors = TradingAccountValidator.Validate(request);

        if (errors.Count > 0)
        {
            return JournalResult<TradingAccountDto>.Invalid(errors);
        }

        TradingAccount account = new() { UserId = userId, CreatedAt = timeProvider.GetUtcNow() };
        Apply(account, request);
        dbContext.TradingAccounts.Add(account);
        await dbContext.SaveChangesAsync(cancellationToken);

        return JournalResult<TradingAccountDto>.Ok(await DtoAsync(userId, account, cancellationToken));
    }

    public async Task<JournalResult<TradingAccountDto>> UpdateAsync(string userId, long id, SaveTradingAccountRequest request, CancellationToken cancellationToken)
    {
        TradingAccount? account = await dbContext.TradingAccounts.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, cancellationToken);

        if (account is null)
        {
            return JournalResult<TradingAccountDto>.Missing();
        }

        IReadOnlyList<string> errors = TradingAccountValidator.Validate(request);

        if (errors.Count > 0)
        {
            return JournalResult<TradingAccountDto>.Invalid(errors);
        }

        Apply(account, request);
        await dbContext.JournalTrades
            .Where(t => t.UserId == userId && t.AccountId == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.Platform, account.Platform), cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        return JournalResult<TradingAccountDto>.Ok(await DtoAsync(userId, account, cancellationToken));
    }

    public async Task<bool> SetArchivedAsync(string userId, long id, bool archived, CancellationToken cancellationToken) =>
        await dbContext.TradingAccounts
            .Where(a => a.Id == id && a.UserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.Archived, archived), cancellationToken) > 0;

    public async Task<IReadOnlyList<TradingAccountDto>> CreateSuggestedAsync(string userId, CancellationToken cancellationToken)
    {
        if (await dbContext.TradingAccounts.AnyAsync(a => a.UserId == userId, cancellationToken))
        {
            return await ListAsync(userId, false, cancellationToken);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();

        foreach (SaveTradingAccountRequest request in AccountRules.Suggested)
        {
            TradingAccount account = new() { UserId = userId, CreatedAt = now };
            Apply(account, request);
            dbContext.TradingAccounts.Add(account);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await ListAsync(userId, false, cancellationToken);
    }

    private static void Apply(TradingAccount account, SaveTradingAccountRequest request)
    {
        account.Name = request.Name.Trim();
        account.Platform = request.Platform.Trim();
        account.Purpose = request.Purpose;
        account.IsDemo = request.IsDemo;
        account.Currency = request.Currency.Trim().ToUpperInvariant();
        account.StartingCapital = request.StartingCapital;
    }

    private async Task<TradingAccountDto> DtoAsync(string userId, TradingAccount account, CancellationToken cancellationToken)
    {
        IReadOnlyList<JournalTradeDto> trades = await journal.ListAsync(userId, null, cancellationToken);
        return ToDto(account, AccountCalculator.Summarize(account, trades, timeProvider.GetUtcNow(), TimeZoneInfo.Local));
    }

    private static TradingAccountDto ToDto(TradingAccount a, AccountSummary summary) =>
        new(a.Id, a.Name, a.Platform, a.Purpose, a.IsDemo, a.Currency, a.StartingCapital, a.Archived, summary);
}
