using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class EuroMillionsSyncOptions
{
    public TimeSpan RequestDelay { get; set; } = TimeSpan.FromSeconds(1.5);
}

public sealed class EuroMillionsSyncService(
    TraderDbContext dbContext,
    IEuroMillionsArchive archive,
    IEuroMillionsService draws,
    TimeProvider timeProvider,
    Microsoft.Extensions.Options.IOptions<EuroMillionsSyncOptions> options,
    ILogger<EuroMillionsSyncService> logger)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<EuroMillionsSyncResult> SyncAsync(CancellationToken cancellationToken)
    {
        if (!await Gate.WaitAsync(0, cancellationToken))
        {
            return new EuroMillionsSyncResult(0, 0, 0, [], "Já está a decorrer uma atualização.");
        }

        try
        {
            DateOnly? latest = await dbContext.EuroMillionsDraws.AsNoTracking().MaxAsync(d => (DateOnly?)d.Date, cancellationToken);
            int thisYear = timeProvider.GetUtcNow().Year;
            int firstYear = latest is null ? EuroMillionsRules.FirstDraw.Year : Math.Min(latest.Value.Year, thisYear);
            int added = 0;
            int duplicates = 0;
            int fetched = 0;
            List<DrawImportError> errors = [];

            for (int year = firstYear; year <= thisYear; year++)
            {
                if (fetched > 0)
                {
                    await Task.Delay(options.Value.RequestDelay, cancellationToken);
                }

                string html;

                try
                {
                    html = await archive.GetYearHtmlAsync(year, cancellationToken);
                }
                catch (HttpRequestException ex)
                {
                    logger.LogWarning("EuroMillions archive {Year} failed: {Message}", year, ex.Message);
                    return new EuroMillionsSyncResult(fetched, added, duplicates, errors, $"Não consegui obter o arquivo de {year}: {ex.Message}");
                }

                fetched++;
                ArchiveParseResult parsed = EuroMillionsArchiveParser.Parse(html);

                if (parsed.RowCount == 0 && year < thisYear)
                {
                    return new EuroMillionsSyncResult(fetched, added, duplicates, errors, $"A página de {year} não tem o formato esperado (o site pode ter mudado).");
                }

                errors.AddRange(parsed.Errors.Select(e => e with { Text = $"{year}: {e.Text}" }));
                DrawImportResult stored = await draws.AddManyAsync(parsed.Draws, cancellationToken);
                added += stored.Added;
                duplicates += stored.Duplicates;
            }

            return new EuroMillionsSyncResult(fetched, added, duplicates, errors, null);
        }
        finally
        {
            Gate.Release();
        }
    }
}

public sealed class EuroMillionsSyncWorker(IServiceScopeFactory scopes, TimeProvider timeProvider, ILogger<EuroMillionsSyncWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(3);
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
            using IServiceScope scope = scopes.CreateScope();
            TraderDbContext db = scope.ServiceProvider.GetRequiredService<TraderDbContext>();

            DateOnly? latest = await db.EuroMillionsDraws.AsNoTracking().MaxAsync(d => (DateOnly?)d.Date, cancellationToken);
            DateOnly? expected = EuroMillionsSchedule.LatestExpectedDraw(timeProvider.GetUtcNow());

            if (latest is not null && !(expected is { } want && latest.Value >= want))
            {
                EuroMillionsSyncResult result = await scope.ServiceProvider.GetRequiredService<EuroMillionsSyncService>().SyncAsync(cancellationToken);
                logger.LogInformation("EuroMillions sync: {Added} new, failure: {Failure}", result.Added, result.Failure);
            }

            if (await db.EuroDreamsDraws.AnyAsync(cancellationToken))
            {
                DateOnly? dreamsLatest = await db.EuroDreamsDraws.AsNoTracking().MaxAsync(d => (DateOnly?)d.Date, cancellationToken);
                DateOnly? dreamsExpected = EuroDreamsSchedule.LatestExpectedDraw(timeProvider.GetUtcNow());

                if (!(dreamsLatest is { } dh && dreamsExpected is { } dw && dh >= dw))
                {
                    EuroMillionsSyncResult dreams = await scope.ServiceProvider.GetRequiredService<EuroDreamsSyncService>().SyncAsync(cancellationToken);
                    logger.LogInformation("EuroDreams sync: {Added} new, failure: {Failure}", dreams.Added, dreams.Failure);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "EuroMillions sync failed");
        }
    }
}
