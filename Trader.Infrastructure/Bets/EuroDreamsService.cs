using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class EuroDreamsArchiveClient(HttpClient httpClient) : IEuroDreamsArchive
{
    public async Task<string> GetYearHtmlAsync(int year, CancellationToken cancellationToken)
    {
        string url = string.Create(CultureInfo.InvariantCulture, $"pt/eurodreams/arquivo-de-resultados-{year}");
        using HttpResponseMessage response = await httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        return System.Text.Encoding.Latin1.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken));
    }
}

public sealed class EuroDreamsService(TraderDbContext dbContext) : IEuroDreamsService
{
    public async Task<IReadOnlyList<EuroDreamsDrawDto>> ListAsync(CancellationToken cancellationToken) =>
        (await dbContext.EuroDreamsDraws.AsNoTracking().OrderByDescending(d => d.Date).ToListAsync(cancellationToken))
            .Select(d => new EuroDreamsDrawDto(d.Date, [d.N1, d.N2, d.N3, d.N4, d.N5, d.N6], d.Dream)).ToList();

    public async Task<EuroDreamsStatsDto> GetStatsAsync(CancellationToken cancellationToken) =>
        EuroDreamsStats.Calculate(await ListAsync(cancellationToken));

    public async Task<DrawImportResult> AddManyAsync(IReadOnlyList<EuroDreamsDrawDto> draws, CancellationToken cancellationToken)
    {
        HashSet<DateOnly> existing = (await dbContext.EuroDreamsDraws.AsNoTracking().Select(d => d.Date).ToListAsync(cancellationToken)).ToHashSet();
        int added = 0;
        int duplicates = 0;

        foreach (EuroDreamsDrawDto draw in draws.DistinctBy(d => d.Date))
        {
            if (!existing.Add(draw.Date))
            {
                duplicates++;
                continue;
            }

            dbContext.EuroDreamsDraws.Add(new EuroDreamsDraw
            {
                Date = draw.Date,
                N1 = draw.Numbers[0], N2 = draw.Numbers[1], N3 = draw.Numbers[2], N4 = draw.Numbers[3], N5 = draw.Numbers[4], N6 = draw.Numbers[5],
                Dream = draw.Dream
            });
            added++;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new DrawImportResult(added, duplicates, []);
    }
}

public sealed class EuroDreamsSyncService(
    TraderDbContext dbContext,
    IEuroDreamsArchive archive,
    IEuroDreamsService draws,
    TimeProvider timeProvider,
    IOptions<EuroMillionsSyncOptions> options,
    ILogger<EuroDreamsSyncService> logger)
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
            DateOnly? latest = await dbContext.EuroDreamsDraws.AsNoTracking().MaxAsync(d => (DateOnly?)d.Date, cancellationToken);
            int thisYear = timeProvider.GetUtcNow().Year;
            int firstYear = latest is null ? EuroDreamsRules.FirstDraw.Year : Math.Min(latest.Value.Year, thisYear);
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
                    logger.LogWarning("EuroDreams archive {Year} failed: {Message}", year, ex.Message);
                    return new EuroMillionsSyncResult(fetched, added, duplicates, errors, $"Não consegui obter o arquivo de {year}: {ex.Message}");
                }

                fetched++;
                DreamsArchiveParseResult parsed = EuroDreamsArchiveParser.Parse(html);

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
