using Microsoft.EntityFrameworkCore;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class EuroMillionsService(TraderDbContext dbContext) : IEuroMillionsService
{
    public async Task<IReadOnlyList<EuroMillionsDrawDto>> ListAsync(CancellationToken cancellationToken) =>
        (await dbContext.EuroMillionsDraws.AsNoTracking().OrderByDescending(d => d.Date).ToListAsync(cancellationToken)).Select(ToDto).ToList();

    public async Task<EuroMillionsStatsDto> GetStatsAsync(CancellationToken cancellationToken) =>
        EuroMillionsStats.Calculate(await ListAsync(cancellationToken));

    public async Task<DrawImportResult> ImportAsync(string text, CancellationToken cancellationToken)
    {
        (IReadOnlyList<EuroMillionsDrawDto> draws, IReadOnlyList<DrawImportError> errors) = EuroMillionsParser.Parse(text);
        (int added, int duplicates) = await StoreAsync(draws, cancellationToken);
        return new DrawImportResult(added, duplicates, errors);
    }

    public async Task<DrawImportResult> AddAsync(AddDrawRequest request, CancellationToken cancellationToken)
    {
        int[] numbers = request.Numbers.Order().ToArray();
        int[] stars = request.Stars.Order().ToArray();

        if (EuroMillionsRules.Validate(request.Date, numbers, stars) is { } reason)
        {
            return new DrawImportResult(0, 0, [new DrawImportError(1, request.Date.ToString("yyyy-MM-dd"), reason)]);
        }

        (int added, int duplicates) = await StoreAsync([new EuroMillionsDrawDto(request.Date, numbers, stars)], cancellationToken);
        return new DrawImportResult(added, duplicates, []);
    }

    public async Task<DrawImportResult> AddManyAsync(IReadOnlyList<EuroMillionsDrawDto> draws, CancellationToken cancellationToken)
    {
        (int added, int duplicates) = await StoreAsync(draws, cancellationToken);
        return new DrawImportResult(added, duplicates, []);
    }

    public async Task<bool> DeleteAsync(DateOnly date, CancellationToken cancellationToken) =>
        await dbContext.EuroMillionsDraws.Where(d => d.Date == date).ExecuteDeleteAsync(cancellationToken) > 0;

    private async Task<(int Added, int Duplicates)> StoreAsync(IReadOnlyList<EuroMillionsDrawDto> draws, CancellationToken cancellationToken)
    {
        HashSet<DateOnly> existing = (await dbContext.EuroMillionsDraws.AsNoTracking().Select(d => d.Date).ToListAsync(cancellationToken)).ToHashSet();
        int added = 0;
        int duplicates = 0;

        foreach (EuroMillionsDrawDto draw in draws.DistinctBy(d => d.Date))
        {
            if (!existing.Add(draw.Date))
            {
                duplicates++;
                continue;
            }

            dbContext.EuroMillionsDraws.Add(new EuroMillionsDraw
            {
                Date = draw.Date,
                N1 = draw.Numbers[0], N2 = draw.Numbers[1], N3 = draw.Numbers[2], N4 = draw.Numbers[3], N5 = draw.Numbers[4],
                S1 = draw.Stars[0], S2 = draw.Stars[1]
            });
            added++;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return (added, duplicates);
    }

    private static EuroMillionsDrawDto ToDto(EuroMillionsDraw d) => new(d.Date, [d.N1, d.N2, d.N3, d.N4, d.N5], [d.S1, d.S2]);
}
