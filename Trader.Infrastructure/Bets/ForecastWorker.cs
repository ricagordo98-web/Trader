using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class ForecastWorker(IServiceScopeFactory scopes, IFootballResults results, IReferenceOdds reference, IFootballNews news, TimeProvider timeProvider, ILogger<ForecastWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PlacardEvery = TimeSpan.FromHours(3);
    private static readonly TimeSpan ClosingLead = TimeSpan.FromMinutes(35);

    private DateTimeOffset _placardAt = DateTimeOffset.MinValue;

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
            await results.RefreshAsync(cancellationToken);
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            IForecastService service = scope.ServiceProvider.GetRequiredService<IForecastService>();
            TraderDbContext dbContext = scope.ServiceProvider.GetRequiredService<TraderDbContext>();
            OddsSnapshot snapshot = await service.CaptureAsync(false, false, cancellationToken);
            DateTimeOffset now = timeProvider.GetUtcNow();
            IReadOnlyList<string> due = reference.Due(await dbContext.ForecastMatches.AsNoTracking().Where(m => m.Start > now).ToListAsync(cancellationToken));

            // The radar only compares prices read at about the same time, so the reference is read first and the books right after.
            await reference.RefreshAsync(due, cancellationToken);
            bool placard = due.Count > 0 || snapshot.Failure is not null && await NeedsPlacardAsync(dbContext, cancellationToken);

            if (placard)
            {
                _placardAt = timeProvider.GetUtcNow();
                await service.CaptureAsync(false, true, cancellationToken);
            }

            await news.RefreshAsync(cancellationToken);
            await service.ForecastFromNewsAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Forecast cycle failed");
        }
    }

    // Reading Placard opens a hidden Edge, so it only runs every few hours or to catch the closing odds of a known match.
    private async Task<bool> NeedsPlacardAsync(TraderDbContext dbContext, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset soon = now + ClosingLead;

        return now - _placardAt >= PlacardEvery || await dbContext.ForecastMatches.AnyAsync(m => m.Start > now && m.Start <= soon, cancellationToken);
    }
}
