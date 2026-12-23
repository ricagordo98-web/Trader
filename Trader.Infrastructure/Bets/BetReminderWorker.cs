using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Trader.Core.Abstractions;
using Trader.Core.Alerts;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class BetReminderWorker(IServiceScopeFactory scopes, TimeProvider timeProvider, ILogger<BetReminderWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, stoppingToken);

            using PeriodicTimer timer = new(CheckEvery);

            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            TraderDbContext db = scope.ServiceProvider.GetRequiredService<TraderDbContext>();
            DateTimeOffset now = timeProvider.GetUtcNow();
            DateTimeOffset limit = now - BetReminders.After;
            List<Bet> pending = await db.Bets.AsNoTracking().Where(b => b.Status == BetStatus.Pending && b.PlacedAt <= limit).ToListAsync(cancellationToken);

            foreach (IGrouping<string, Bet> group in pending.GroupBy(b => b.UserId))
            {
                HashSet<string> sent = (await db.Alerts.AsNoTracking()
                    .Where(a => a.UserId == group.Key && a.Kind == AlertKind.BetReminder)
                    .Select(a => a.Title)
                    .ToListAsync(cancellationToken)).ToHashSet();

                IReadOnlyList<Alert> due = BetReminders.Due(group.Key, group, sent, now);

                if (due.Count > 0)
                {
                    await scope.ServiceProvider.GetRequiredService<IAlertService>().RaiseAsync(due, cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Bet reminder cycle failed");
        }
    }
}
