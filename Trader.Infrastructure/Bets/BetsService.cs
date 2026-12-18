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
    private static readonly BetLimits NoLimits = new(0, 0);

    public async Task<BetsOverview> GetOverviewAsync(string userId, CancellationToken cancellationToken)
    {
        List<Bet> bets = await LoadAsync(userId, cancellationToken);
        BetLimits limits = await GetLimitsAsync(userId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        TimeZoneInfo zone = TimeZoneInfo.Local;

        return new BetsOverview(
            bets.OrderByDescending(b => b.PlacedAt).Select(BetCalculator.ToDto).ToList(),
            BetCalculator.Summarize(bets, now, zone),
            limits,
            BetGuard.Warnings(bets, limits, now, zone),
            BetGuard.CanPlace(bets, limits, 0.01, now, zone));
    }

    public async Task<JournalResult<BetDto>> PlaceAsync(string userId, SaveBetRequest request, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> errors = BetValidator.ValidateNew(request);

        if (errors.Count > 0)
        {
            return JournalResult<BetDto>.Invalid(errors);
        }

        List<Bet> bets = await LoadAsync(userId, cancellationToken);
        BetLimits limits = await GetLimitsAsync(userId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        if (BetGuard.CanPlace(bets, limits, request.Stake, now, TimeZoneInfo.Local) is { } blocked)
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

    public async Task<IReadOnlyList<string>> SaveLimitsAsync(string userId, BetLimits limits, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> errors = BetValidator.ValidateLimits(limits);

        if (errors.Count > 0)
        {
            return errors;
        }

        string json = JsonSerializer.Serialize(limits, JsonOptions);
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
        return [];
    }

    private async Task<List<Bet>> LoadAsync(string userId, CancellationToken cancellationToken) =>
        await dbContext.Bets.AsNoTracking().Where(b => b.UserId == userId).ToListAsync(cancellationToken);

    private async Task<BetLimits> GetLimitsAsync(string userId, CancellationToken cancellationToken)
    {
        AppSetting? setting = await dbContext.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == LimitsKey(userId), cancellationToken);
        return setting is null ? NoLimits : JsonSerializer.Deserialize<BetLimits>(setting.Value, JsonOptions) ?? NoLimits;
    }

    private static string LimitsKey(string userId) => $"bets:{userId}";
}
