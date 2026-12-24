using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class ForecastService(TraderDbContext dbContext, IOddsService odds, IFootballResults results, IReferenceOdds reference, INewsForecaster news, TimeProvider timeProvider) : IForecastService
{
    private const int RecentCount = 30;
    private const int NewsPerCycle = 4;
    private static readonly TimeSpan NewsWindow = TimeSpan.FromHours(12);
    private static readonly TimeSpan MatchLength = TimeSpan.FromHours(2);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<ForecastOverview> GetAsync(string userId, bool refresh, bool includePlacard, CancellationToken cancellationToken)
    {
        OddsSnapshot snapshot = await CaptureAsync(refresh, includePlacard, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        List<ForecastMatch> matches = await dbContext.ForecastMatches.AsNoTracking()
            .Include(m => m.Forecasts.Where(f => f.UserId == string.Empty || f.UserId == userId))
            .OrderBy(m => m.Start)
            .ToListAsync(cancellationToken);
        List<ForecastMatch> settled = matches.Where(m => !m.Voided && m.HomeGoals is not null && m.AwayGoals is not null).ToList();
        List<ValueSignal> signals = await dbContext.ValueSignals.AsNoTracking().Include(s => s.Match).ToListAsync(cancellationToken);
        List<ForecastMatch> started = matches.Where(m => m.Start <= now).ToList();

        return new ForecastOverview(
            matches.Where(m => m.Start > now && !m.Voided).Select(ToDto).ToList(),
            Enum.GetValues<ForecasterKind>().Select(kind => Standing(kind, settled)).ToList(),
            new RadarOverview(
                reference.Configured,
                reference.Note,
                reference.UpdatedAt,
                reference.CreditsLeft,
                signals.Where(s => s.Match.Start > now && !s.Match.Voided).Select(s => ValueRadar.ToDto(s, now)).OrderByDescending(s => s.Fresh).ThenByDescending(s => s.Edge).ToList(),
                ValueRadar.Track(signals)),
            news.Enabled,
            started.Where(m => IsAwaiting(m) && m.Start + MatchLength <= now).Select(ToResult).ToList(),
            started.Where(m => !IsAwaiting(m)).OrderByDescending(m => m.Start).Take(RecentCount).Select(ToResult).ToList(),
            results.Configured,
            results.Note,
            snapshot.Failure,
            snapshot.PlacardNote);
    }

    public async Task ForecastFromNewsAsync(CancellationToken cancellationToken)
    {
        if (!news.Enabled)
        {
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset limit = now + NewsWindow;
        DateTimeOffset oldestOdds = now - ValueRadar.MaxGap;
        List<ForecastMatch> matches = await dbContext.ForecastMatches
            .Where(m => m.Start > now && m.Start <= limit && !m.Voided && m.OddsAt >= oldestOdds && m.Forecasts.All(f => f.Forecaster != ForecasterKind.News))
            .OrderBy(m => m.Start)
            .ToListAsync(cancellationToken);

        foreach (ForecastMatch match in matches.Where(news.HasNewHeadlines).Take(NewsPerCycle).ToList())
        {
            NewsForecast? forecast = await news.PredictAsync(match, cancellationToken);

            if (forecast is null || match.Start <= timeProvider.GetUtcNow())
            {
                continue;
            }

            MatchForecast stored = Add(match, ForecasterKind.News, forecast.Probabilities, timeProvider.GetUtcNow(), string.Empty);
            stored.Reason = forecast.Reason;
            stored.Evidence = JsonSerializer.Serialize(forecast.Headlines.Select(h => new HeadlineLink(h.Source, h.Title, h.Url)));
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<string?> SaveMineAsync(string userId, long matchId, SaveForecastRequest request, CancellationToken cancellationToken)
    {
        if (ForecastValidator.Validate(request) is { } error)
        {
            return error;
        }

        await Gate.WaitAsync(cancellationToken);

        try
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            ForecastMatch? match = await dbContext.ForecastMatches
                .Include(m => m.Forecasts.Where(f => f.UserId == userId))
                .FirstOrDefaultAsync(m => m.Id == matchId, cancellationToken);

            if (match is null)
            {
                return "Não encontrei esse jogo.";
            }

            if (match.Start <= now || match.Voided)
            {
                return "O jogo já começou: a previsão fica fechada.";
            }

            match.Forecasts.RemoveAll(f => f.Forecaster == ForecasterKind.Mine && f.UserId == userId);
            Add(match, ForecasterKind.Mine, new OutcomeProbabilities(request.Home, request.Draw, request.Away), now, userId);
            await dbContext.SaveChangesAsync(cancellationToken);
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<string?> SaveResultAsync(long matchId, SaveMatchResultRequest request, CancellationToken cancellationToken)
    {
        if (ForecastValidator.Validate(request) is { } error)
        {
            return error;
        }

        ForecastMatch? match = await dbContext.ForecastMatches.FirstOrDefaultAsync(m => m.Id == matchId, cancellationToken);

        if (match is null)
        {
            return "Não encontrei esse jogo.";
        }

        if (match.Start > timeProvider.GetUtcNow())
        {
            return "O jogo ainda não começou.";
        }

        if (!IsAwaiting(match) && !match.ManualResult)
        {
            return "Este resultado veio da fonte automática e não se altera à mão.";
        }

        match.Voided = request.Voided;
        match.HomeGoals = request.Voided ? null : request.HomeGoals;
        match.AwayGoals = request.Voided ? null : request.AwayGoals;
        match.ManualResult = true;
        await dbContext.SaveChangesAsync(cancellationToken);
        return null;
    }

    public async Task<OddsSnapshot> CaptureAsync(bool refresh, bool includePlacard, CancellationToken cancellationToken)
    {
        OddsSnapshot snapshot = includePlacard
            ? await odds.RefreshPlacardAsync(refresh, cancellationToken)
            : await odds.GetAsync(refresh, cancellationToken);
        await Gate.WaitAsync(cancellationToken);

        try
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            await StoreOddsAsync(snapshot, now, cancellationToken);
            await SettleAsync(now, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            Gate.Release();
        }

        return snapshot;
    }

    private async Task StoreOddsAsync(OddsSnapshot snapshot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<ForecastMatch> known = await dbContext.ForecastMatches
            .Include(m => m.Forecasts.Where(f => f.UserId == string.Empty))
            .Where(m => m.Start > now)
            .ToListAsync(cancellationToken);

        await dbContext.ValueSignals.Where(s => s.Match.Start > now).LoadAsync(cancellationToken);
        IReadOnlyList<ReferencePrice> references = reference.Prices;

        foreach (ListedMatch item in ListedMatch.From(snapshot).Where(i => i.Match.Start > now))
        {
            OddsMatchDto listed = item.Match;
            ForecastMatch? match = known.FirstOrDefault(m => m.EventId == listed.Id) ?? known.FirstOrDefault(item.IsSameMatch);

            if (match is null)
            {
                match = new ForecastMatch { EventId = listed.Id, Competition = listed.Competition, Home = listed.Home, Away = listed.Away };
                dbContext.ForecastMatches.Add(match);
                known.Add(match);
            }

            if (item.At >= match.OddsAt)
            {
                match.Source = listed.Source;
                match.Start = listed.Start;
                match.HomeOdds = listed.HomeOdds;
                match.DrawOdds = listed.DrawOdds;
                match.AwayOdds = listed.AwayOdds;
                match.OddsAt = item.At;
            }

            AddMissingForecasts(match, now);
            StoreSignals(match, item.Prices(snapshot.PlacardAt), references, now);
        }
    }

    private void StoreSignals(ForecastMatch match, IReadOnlyList<BookPrice> prices, IReadOnlyList<ReferencePrice> references, DateTimeOffset now)
    {
        if (ValueRadar.Match(match, references) is not { } fair)
        {
            return;
        }

        foreach (ValueSignal signal in ValueRadar.Find(prices, fair, now))
        {
            if (dbContext.ValueSignals.Local.FirstOrDefault(s => s.Match == match && s.Outcome == signal.Outcome) is { } existing)
            {
                existing.LastSeenAt = now;
                continue;
            }

            signal.Match = match;
            dbContext.ValueSignals.Add(signal);
        }
    }

    private void AddMissingForecasts(ForecastMatch match, DateTimeOffset now)
    {
        foreach (ForecasterKind kind in new[] { ForecasterKind.Market, ForecasterKind.Ratings, ForecasterKind.Random })
        {
            if (match.Forecasts.All(f => f.Forecaster != kind) && Predict(kind, match) is { } forecast)
            {
                Add(match, kind, forecast, now, string.Empty);
            }
        }
    }

    private OutcomeProbabilities? Predict(ForecasterKind kind, ForecastMatch match) => kind switch
    {
        ForecasterKind.Market => FairOdds.FromOdds(match.HomeOdds, match.DrawOdds, match.AwayOdds),
        ForecasterKind.Ratings => FixtureMatcher.Find(match, results.Fixtures) is { } fixture ? results.Ratings.Predict(fixture) : null,
        ForecasterKind.Random => RandomForecaster.Predict(match.EventId),
        _ => null
    };

    private async Task SettleAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<FootballFixture> finished = results.Fixtures.Where(f => f.HomeGoals is not null).ToList();

        if (finished.Count == 0)
        {
            return;
        }

        List<ForecastMatch> pending = await dbContext.ForecastMatches
            .Where(m => m.Start <= now && m.HomeGoals == null && !m.Voided)
            .ToListAsync(cancellationToken);

        foreach (ForecastMatch match in pending)
        {
            if (FixtureMatcher.Find(match, finished) is { } fixture)
            {
                match.HomeGoals = fixture.HomeGoals;
                match.AwayGoals = fixture.AwayGoals;
            }
        }
    }

    private static MatchForecast Add(ForecastMatch match, ForecasterKind kind, OutcomeProbabilities forecast, DateTimeOffset now, string userId)
    {
        MatchForecast added = new()
        {
            Forecaster = kind,
            UserId = userId,
            CreatedAt = now,
            Home = forecast.Home,
            Draw = forecast.Draw,
            Away = forecast.Away,
            HomeOdds = match.HomeOdds,
            DrawOdds = match.DrawOdds,
            AwayOdds = match.AwayOdds
        };
        match.Forecasts.Add(added);
        return added;
    }

    private static ArenaStanding Standing(ForecasterKind kind, IReadOnlyList<ForecastMatch> settled) =>
        ForecastArena.Evaluate(kind, settled
            .SelectMany(m => m.Forecasts.Where(f => f.Forecaster == kind).Select(f => (m, f)))
            .ToList());

    private static bool IsAwaiting(ForecastMatch match) => !match.Voided && match.HomeGoals is null;

    private static MatchForecastDto ToDto(ForecastMatch match)
    {
        OutcomeProbabilities market = FairOdds.FromOdds(match.HomeOdds, match.DrawOdds, match.AwayOdds)!;

        return new MatchForecastDto(
            match.Id, match.Source, match.Competition, match.Home, match.Away, match.Start,
            match.HomeOdds, match.DrawOdds, match.AwayOdds,
            market,
            GoalModel.FromOutcome(market),
            Of(match, ForecasterKind.Ratings),
            NewsOf(match),
            Of(match, ForecasterKind.Mine),
            ForecastReading.For(match.Home, match.Away, market));
    }

    private static ForecastResultDto ToResult(ForecastMatch match) =>
        new(match.Id, match.Competition, match.Home, match.Away, match.Start, match.HomeGoals, match.AwayGoals, match.Voided, match.ManualResult, Of(match, ForecasterKind.Market));

    private static NewsForecastDto? NewsOf(ForecastMatch match) =>
        match.Forecasts.FirstOrDefault(f => f.Forecaster == ForecasterKind.News) is { } f
            ? new NewsForecastDto(new OutcomeProbabilities(f.Home, f.Draw, f.Away), f.Reason ?? string.Empty, f.Evidence is null ? [] : JsonSerializer.Deserialize<List<HeadlineLink>>(f.Evidence) ?? [], f.CreatedAt)
            : null;

    private static OutcomeProbabilities? Of(ForecastMatch match, ForecasterKind kind) =>
        match.Forecasts.FirstOrDefault(f => f.Forecaster == kind) is { } f ? new OutcomeProbabilities(f.Home, f.Draw, f.Away) : null;
}
