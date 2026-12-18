using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Core.Models;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class BetsService(TraderDbContext dbContext, TimeProvider timeProvider) : IBetsService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan TransferDeleteWindow = TimeSpan.FromHours(24);

    public async Task<BetsOverview> GetOverviewAsync(string userId, CancellationToken cancellationToken)
    {
        List<Bet> bets = await LoadAsync(userId, cancellationToken);
        BetLimitsState state = await GetStateAsync(userId, cancellationToken);
        List<BetTransfer> transfers = await dbContext.BetTransfers.AsNoTracking().Where(t => t.UserId == userId).OrderByDescending(t => t.Date).ToListAsync(cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        TimeZoneInfo zone = TimeZoneInfo.Local;
        BetSummary summary = BetCalculator.Summarize(bets, now, zone);

        return new BetsOverview(
            bets.OrderByDescending(b => b.PlacedAt).Select(BetCalculator.ToDto).ToList(),
            summary,
            state,
            BetGuard.Warnings(bets, state.Effective, now, zone),
            BetGuard.CanPlace(bets, state.Effective, 0.01, now, zone, state.PausedUntil),
            transfers.Select(t => ToDto(t, now)).ToList(),
            Cash(transfers, bets, summary),
            BetStatistics.Track(bets),
            BetBreakdownCalculator.Calculate(bets));
    }

    public async Task<JournalResult<BetDto>> PlaceAsync(string userId, SaveBetRequest request, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> errors = BetValidator.ValidateNew(request);

        if (errors.Count > 0)
        {
            return JournalResult<BetDto>.Invalid(errors);
        }

        List<Bet> bets = await LoadAsync(userId, cancellationToken);
        BetLimitsState state = await GetStateAsync(userId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        if (BetGuard.CanPlace(bets, state.Effective, request.Stake, now, TimeZoneInfo.Local, state.PausedUntil) is { } blocked)
        {
            return JournalResult<BetDto>.Invalid([blocked]);
        }

        Bet bet = new()
        {
            UserId = userId,
            PlacedAt = request.PlacedAt ?? now,
            Kind = request.Kind,
            Description = request.Description.Trim(),
            Platform = request.Platform?.Trim() ?? string.Empty,
            Stake = request.Stake,
            Odds = request.Odds,
            Status = BetStatus.Pending
        };

        dbContext.Bets.Add(bet);
        await dbContext.SaveChangesAsync(cancellationToken);
        return JournalResult<BetDto>.Ok(BetCalculator.ToDto(bet));
    }

    public async Task<JournalResult<BetDto>> SettleAsync(string userId, long id, SettleBetRequest request, CancellationToken cancellationToken)
    {
        Bet? bet = await dbContext.Bets.FirstOrDefaultAsync(b => b.Id == id && b.UserId == userId, cancellationToken);

        if (bet is null)
        {
            return JournalResult<BetDto>.Missing();
        }

        if (BetValidator.Settle(bet, request, out double returned) is { } error)
        {
            return JournalResult<BetDto>.Invalid([error]);
        }

        bet.Status = request.Status;
        bet.Returned = returned;
        bet.SettledAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        return JournalResult<BetDto>.Ok(BetCalculator.ToDto(bet));
    }

    public async Task<JournalResult<BetDto>> SetClosingOddsAsync(string userId, long id, ClosingOddsRequest request, CancellationToken cancellationToken)
    {
        Bet? bet = await dbContext.Bets.FirstOrDefaultAsync(b => b.Id == id && b.UserId == userId, cancellationToken);

        if (bet is null)
        {
            return JournalResult<BetDto>.Missing();
        }

        if (BetValidator.ValidateClosingOdds(request.ClosingOdds) is { } error)
        {
            return JournalResult<BetDto>.Invalid([error]);
        }

        bet.ClosingOdds = request.ClosingOdds;
        await dbContext.SaveChangesAsync(cancellationToken);
        return JournalResult<BetDto>.Ok(BetCalculator.ToDto(bet));
    }

    public async Task<BetDeleteResult> DeleteAsync(string userId, long id, CancellationToken cancellationToken)
    {
        BetStatus? status = await dbContext.Bets.AsNoTracking().Where(b => b.Id == id && b.UserId == userId).Select(b => (BetStatus?)b.Status).FirstOrDefaultAsync(cancellationToken);

        if (status is null)
        {
            return BetDeleteResult.NotFound;
        }

        if (status != BetStatus.Pending)
        {
            return BetDeleteResult.NotAllowed;
        }

        await dbContext.Bets.Where(b => b.Id == id && b.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        return BetDeleteResult.Deleted;
    }

    public async Task<LimitsSaveResult> SaveLimitsAsync(string userId, BetLimits limits, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> errors = BetValidator.ValidateLimits(limits);

        if (errors.Count > 0)
        {
            return new LimitsSaveResult(errors, false, null);
        }

        BetLimitsState current = await GetStateAsync(userId, cancellationToken);
        (BetLimitsState next, bool delayed) = BetLimitRules.Apply(current, limits, timeProvider.GetUtcNow());
        await SaveStateAsync(userId, next, cancellationToken);
        return new LimitsSaveResult([], delayed, next.PendingEffectiveAt);
    }

    public async Task<IReadOnlyList<string>> PauseAsync(string userId, DateTimeOffset until, CancellationToken cancellationToken)
    {
        BetLimitsState current = await GetStateAsync(userId, cancellationToken);

        if (BetLimitRules.ExtendPause(current, until, timeProvider.GetUtcNow(), out BetLimitsState next) is { } error)
        {
            return [error];
        }

        await SaveStateAsync(userId, next, cancellationToken);
        return [];
    }

    public async Task<JournalResult<TransferDto>> AddTransferAsync(string userId, SaveTransferRequest request, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> errors = BetValidator.ValidateTransfer(request);

        if (errors.Count > 0)
        {
            return JournalResult<TransferDto>.Invalid(errors);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        BetTransfer transfer = new()
        {
            UserId = userId,
            Date = request.Date ?? now,
            Platform = request.Platform.Trim(),
            Direction = request.Direction,
            Amount = request.Amount,
            Note = request.Note?.Trim() ?? string.Empty,
            CreatedAt = now
        };

        dbContext.BetTransfers.Add(transfer);
        await dbContext.SaveChangesAsync(cancellationToken);
        return JournalResult<TransferDto>.Ok(ToDto(transfer, now));
    }

    public async Task<BetDeleteResult> DeleteTransferAsync(string userId, long id, CancellationToken cancellationToken)
    {
        BetTransfer? transfer = await dbContext.BetTransfers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId, cancellationToken);

        if (transfer is null)
        {
            return BetDeleteResult.NotFound;
        }

        if (timeProvider.GetUtcNow() - transfer.CreatedAt > TransferDeleteWindow)
        {
            return BetDeleteResult.NotAllowed;
        }

        await dbContext.BetTransfers.Where(t => t.Id == id && t.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        return BetDeleteResult.Deleted;
    }

    private static TransferDto ToDto(BetTransfer t, DateTimeOffset now) =>
        new(t.Id, t.Date, t.Platform, t.Direction, t.Amount, t.Note, now - t.CreatedAt <= TransferDeleteWindow);

    private static CashSummary Cash(IReadOnlyList<BetTransfer> transfers, IReadOnlyList<Bet> bets, BetSummary summary)
    {
        double deposited = transfers.Where(t => t.Direction == TransferDirection.Deposit).Sum(t => t.Amount);
        double withdrawn = transfers.Where(t => t.Direction == TransferDirection.Withdrawal).Sum(t => t.Amount);
        List<PlatformCash> byPlatform = transfers
            .GroupBy(t => t.Platform, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                double d = g.Where(t => t.Direction == TransferDirection.Deposit).Sum(t => t.Amount);
                double w = g.Where(t => t.Direction == TransferDirection.Withdrawal).Sum(t => t.Amount);
                return new PlatformCash(g.Key, d, w, w - d);
            })
            .OrderBy(p => p.NetCash)
            .ToList();
        double pending = bets.Where(b => b.Status == BetStatus.Pending).Sum(b => b.Stake);

        return new CashSummary(deposited, withdrawn, withdrawn - deposited, byPlatform, deposited - withdrawn + summary.Net - pending);
    }

    private async Task<List<Bet>> LoadAsync(string userId, CancellationToken cancellationToken) =>
        await dbContext.Bets.AsNoTracking().Where(b => b.UserId == userId).ToListAsync(cancellationToken);

    private async Task<BetLimitsState> GetStateAsync(string userId, CancellationToken cancellationToken)
    {
        AppSetting? setting = await dbContext.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == LimitsKey(userId), cancellationToken);
        BetLimitsState state = setting is null ? new BetLimitsState() : JsonSerializer.Deserialize<BetLimitsState>(setting.Value, JsonOptions) ?? new BetLimitsState();
        return BetLimitRules.Normalize(state, timeProvider.GetUtcNow());
    }

    private async Task SaveStateAsync(string userId, BetLimitsState state, CancellationToken cancellationToken)
    {
        string json = JsonSerializer.Serialize(state, JsonOptions);
        AppSetting? setting = await dbContext.AppSettings.FirstOrDefaultAsync(s => s.Key == LimitsKey(userId), cancellationToken);

        if (setting is null)
        {
            dbContext.AppSettings.Add(new AppSetting { Key = LimitsKey(userId), Value = json });
        }
        else
        {
            setting.Value = json;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string LimitsKey(string userId) => $"bets:{userId}";
}
