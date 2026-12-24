using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class MatchStatsService(TraderDbContext dbContext, IMatchStatsFeed feed, TimeProvider timeProvider) : IMatchStatsService
{
    private const int MaxOpenBets = 200;
    private const int FinishedCount = 40;
    private static readonly TimeSpan UpcomingWindow = TimeSpan.FromDays(10);
    private static readonly TimeSpan ForecastWindow = TimeSpan.FromHours(24);
    private static readonly StatKind[] HeadlineKinds = [StatKind.Corners, StatKind.Shots, StatKind.OnTarget, StatKind.Cards];

    public async Task<StatOverview> GetAsync(string userId, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<int, StatLeague> models = await feed.ModelsAsync(cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset limit = now + UpcomingWindow;
        List<StatMatch> upcoming = await dbContext.StatMatches.AsNoTracking()
            .Where(m => m.Status == StatMatchStatus.Scheduled && m.Start > now && m.Start <= limit)
            .OrderBy(m => m.Start)
            .ToListAsync(cancellationToken);
        var progress = await dbContext.StatMatches
            .Where(m => m.Status == StatMatchStatus.Finished)
            .GroupBy(m => m.LeagueId)
            .Select(g => new { League = g.Key, Total = g.Count(), Loaded = g.Count(m => m.HasStats) })
            .ToListAsync(cancellationToken);
        List<StatForecast> live = await dbContext.StatForecasts.AsNoTracking().Include(f => f.Match).Where(f => f.Match.Start <= now && f.Match.Status != StatMatchStatus.Cancelled).ToListAsync(cancellationToken);
        List<StatBet> bets = await dbContext.StatBets.AsNoTracking().Include(b => b.Match).Where(b => b.UserId == userId).OrderByDescending(b => b.CreatedAt).ToListAsync(cancellationToken);

        return new StatOverview(
            feed.Configured,
            feed.Note,
            upcoming.Where(m => models.TryGetValue(m.LeagueId, out StatLeague? l) && l.Ready).Select(m => Summary(m, models[m.LeagueId])).Where(m => m.Headlines.Count > 0).ToList(),
            feed.Leagues.Select(l => new StatLeagueDto(
                l.Name,
                models[l.Id].Ready,
                progress.FirstOrDefault(p => p.League == l.Id)?.Loaded ?? 0,
                progress.FirstOrDefault(p => p.League == l.Id)?.Total ?? 0,
                Enum.GetValues<StatKind>().Select(k => Standing(k, models[l.Id], live, bets)).ToList())).ToList(),
            bets.Select(ToDto).ToList(),
            live.GroupBy(f => f.MatchId).OrderByDescending(g => g.First().Match.Start).Take(FinishedCount).Select(g => Finished(g.First().Match, g)).ToList(),
            Calibrate(models.Values.Where(l => l.Ready)),
            Calibrate(live));
    }

    public async Task<StatMatchDetail?> GetMatchAsync(string userId, long matchId, CancellationToken cancellationToken)
    {
        StatMatch? match = await dbContext.StatMatches.AsNoTracking().FirstOrDefaultAsync(m => m.Id == matchId, cancellationToken);

        if (match is null || !(await feed.ModelsAsync(cancellationToken)).TryGetValue(match.LeagueId, out StatLeague? league))
        {
            return null;
        }

        bool open = IsOpen(match);

        if (open && !league.Ready)
        {
            return null;
        }

        List<StatForecast> forecasts = open ? [] : await dbContext.StatForecasts.AsNoTracking().Include(f => f.Match).Where(f => f.MatchId == matchId).ToListAsync(cancellationToken);
        List<StatBet> bets = await dbContext.StatBets.AsNoTracking().Include(b => b.Match).Where(b => b.UserId == userId && b.MatchId == matchId).OrderByDescending(b => b.CreatedAt).ToListAsync(cancellationToken);

        return new StatMatchDetail(
            match.Id, LeagueName(match.LeagueId), match.Home, match.Away, match.Start, open, match.Referee,
            open ? Enum.GetValues<StatKind>().Select(k => league.Market(k, match)).OfType<StatMarketDto>().ToList() : [],
            bets.Select(ToDto).ToList(),
            forecasts.Count > 0,
            Results(forecasts));
    }

    public async Task<string?> SaveBetAsync(string userId, long matchId, SaveStatBetRequest request, CancellationToken cancellationToken)
    {
        if (StatOdds.Validate(request) is { } error)
        {
            return error;
        }

        StatMatch? match = await dbContext.StatMatches.FirstOrDefaultAsync(m => m.Id == matchId, cancellationToken);

        if (match is null)
        {
            return "Não encontrei esse jogo.";
        }

        if (!IsOpen(match))
        {
            return "O jogo já começou: não dá para registar mais apostas.";
        }

        if (!(await feed.ModelsAsync(cancellationToken)).TryGetValue(match.LeagueId, out StatLeague? league) || league.Expect(request.Kind, match) is not { } expected)
        {
            return "Ainda não há dados suficientes destas equipas.";
        }

        if (await dbContext.StatBets.CountAsync(b => b.UserId == userId && b.Match.Status == StatMatchStatus.Scheduled, cancellationToken) >= MaxOpenBets)
        {
            return $"Já tens {MaxOpenBets} apostas em papel por resolver.";
        }

        if (await dbContext.StatBets.AnyAsync(b => b.UserId == userId && b.MatchId == matchId && b.Kind == request.Kind && b.Side == request.Side && b.Line == request.Line && b.Over == request.Over, cancellationToken))
        {
            return "Já registaste esta aposta. Apaga-a primeiro se a odd mudou.";
        }

        double over = StatOdds.Over(request.Kind, request.Side, expected, request.Line);
        dbContext.StatBets.Add(new StatBet
        {
            UserId = userId,
            MatchId = matchId,
            Kind = request.Kind,
            Side = request.Side,
            Line = request.Line,
            Over = request.Over,
            Price = request.Price,
            Probability = request.Over ? over : 1 - over,
            CreatedAt = timeProvider.GetUtcNow()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return null;
    }

    public async Task<string?> DeleteBetAsync(string userId, long betId, CancellationToken cancellationToken)
    {
        StatBet? bet = await dbContext.StatBets.Include(b => b.Match).FirstOrDefaultAsync(b => b.Id == betId && b.UserId == userId, cancellationToken);

        if (bet is null)
        {
            return "Não encontrei essa aposta.";
        }

        // Deleting after kickoff would let losing bets disappear from the record.
        if (!IsOpen(bet.Match))
        {
            return "O jogo já começou: a aposta fica no registo.";
        }

        dbContext.StatBets.Remove(bet);
        await dbContext.SaveChangesAsync(cancellationToken);
        return null;
    }

    // Updated until kickoff, because the referee is only known close to the match. The last version is the one that counts.
    public async Task StoreForecastsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<int, StatLeague> models = await feed.ModelsAsync(cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset limit = now + ForecastWindow;
        List<StatMatch> matches = await dbContext.StatMatches.Where(m => m.Status == StatMatchStatus.Scheduled && m.Start > now && m.Start <= limit).ToListAsync(cancellationToken);
        List<long> ids = matches.Select(m => m.Id).ToList();
        List<StatForecast> stored = await dbContext.StatForecasts.Where(f => ids.Contains(f.MatchId)).ToListAsync(cancellationToken);

        foreach (StatMatch match in matches)
        {
            if (!models.TryGetValue(match.LeagueId, out StatLeague? league) || !league.Ready)
            {
                continue;
            }

            foreach (StatKind kind in Enum.GetValues<StatKind>())
            {
                if (league.Expect(kind, match) is not { } expected)
                {
                    continue;
                }

                StatForecast? forecast = stored.FirstOrDefault(f => f.MatchId == match.Id && f.Kind == kind);

                if (forecast is null)
                {
                    forecast = new StatForecast { MatchId = match.Id, Kind = kind };
                    dbContext.StatForecasts.Add(forecast);
                }

                forecast.UpdatedAt = now;
                forecast.Model = JsonSerializer.Serialize(StatScore.Probabilities(kind, expected));
                forecast.Average = JsonSerializer.Serialize(league.Averages(kind));
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private bool IsOpen(StatMatch match) => match.Status == StatMatchStatus.Scheduled && match.Start > timeProvider.GetUtcNow();

    private string LeagueName(int id) => feed.Leagues.First(l => l.Id == id).Name;

    private StatMatchSummary Summary(StatMatch match, StatLeague league) => new(
        match.Id, LeagueName(match.LeagueId), match.Home, match.Away, match.Start,
        HeadlineKinds.Select(k => league.Expect(k, match) is { } expected ? Headline(k, expected) : null).OfType<StatHeadline>().ToList());

    private StatFinishedMatch Finished(StatMatch match, IEnumerable<StatForecast> forecasts)
    {
        List<StatLineResult> lines = Results(forecasts).SelectMany(r => r.Lines).ToList();
        return new StatFinishedMatch(match.Id, LeagueName(match.LeagueId), match.Home, match.Away, match.Start, match.HomeGoals, match.AwayGoals, lines.Count(l => l.Right), lines.Count, lines.Sum(l => l.Confidence));
    }

    // Goals arrive before the other statistics, so a match waits until all of them are in.
    private static IReadOnlyList<StatMarketResult> Results(IEnumerable<StatForecast> forecasts) =>
        forecasts.Where(f => f.Match.HasStats).OrderBy(f => f.Kind).Select(f => StatResults.For(f.Kind, Read(f.Model), f.Match)).OfType<StatMarketResult>().ToList();

    private static IReadOnlyList<StatCalibrationBand> Calibrate(IEnumerable<StatLeague> leagues)
    {
        StatCalibration total = new();

        foreach (StatLeague league in leagues)
        {
            foreach (StatKind kind in Enum.GetValues<StatKind>())
            {
                total.Add(league.Calibration(kind));
            }
        }

        return total.ToBands();
    }

    private static IReadOnlyList<StatCalibrationBand> Calibrate(IEnumerable<StatForecast> forecasts)
    {
        StatCalibration total = new();

        foreach (StatLineResult line in Results(forecasts).SelectMany(r => r.Lines))
        {
            total.Add(line.Probability, line.Happened);
        }

        return total.ToBands();
    }

    private static StatHeadline Headline(StatKind kind, StatExpectation expected)
    {
        double line = StatSettings.For(kind).MatchLines[1];
        return new StatHeadline(kind, expected.Home + expected.Away, line, StatOdds.Over(kind, StatSide.Match, expected, line));
    }

    private static StatStanding Standing(StatKind kind, StatLeague league, IReadOnlyList<StatForecast> live, IReadOnlyList<StatBet> bets)
    {
        List<StatSample> samples = live
            .Where(f => f.Kind == kind && f.Match.LeagueId == league.Id && f.Match.Value(kind) is not null)
            .Select(f => StatScore.Compare(kind, Read(f.Model), Read(f.Average), f.Match.Value(kind)!.Value))
            .ToList();
        List<double> returns = bets
            .Where(b => b.Kind == kind && b.Match.LeagueId == league.Id && Won(b) is not null)
            .Select(b => Won(b) == true ? b.Price - 1 : -1)
            .ToList();

        return new StatStanding(kind, league.Check(kind), StatScore.Summarise(samples), returns.Count, returns.Count > 0 ? returns.Average() : null, ForecastArena.Margin(returns));
    }

    private static double[] Read(string json) => JsonSerializer.Deserialize<double[]>(json)!;

    private static int? Result(StatBet bet) => bet.Match.Value(bet.Kind) is { } value
        ? bet.Side switch { StatSide.Match => value.Home + value.Away, StatSide.Home => value.Home, _ => value.Away }
        : null;

    private static bool? Won(StatBet bet) => Result(bet) is { } result ? result > bet.Line == bet.Over : null;

    private static StatBetDto ToDto(StatBet bet) => new(
        bet.Id, bet.MatchId, bet.Match.Home, bet.Match.Away, bet.Match.Start, bet.Kind, bet.Side, bet.Line, bet.Over, bet.Price, bet.Probability,
        Result(bet), Won(bet), bet.Match.Status == StatMatchStatus.Cancelled);
}
